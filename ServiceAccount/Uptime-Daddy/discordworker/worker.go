package discordworker

import (
	"context"
	"encoding/json"
	"fmt"
	"log"
	"math"
	"net/http"
	"os"
	"os/signal"
	"sync"
	"sync/atomic"
	"syscall"
	"time"

	"github.com/bwmarrin/discordgo"
	mqtt "github.com/eclipse/paho.mqtt.golang"
	"github.com/jackc/pgx/v5/pgxpool"
	"github.com/joho/godotenv"
)

const (
	topicNotificationEvents = "uptime/discord/notification_events"
	topicReportRequests     = "uptime/discord/report_requests"
)

type stats struct {
	processed atomic.Uint64
	failures  atomic.Uint64
	discordOK atomic.Uint64
}

func (s *stats) ok() {
	s.processed.Add(1)
	s.discordOK.Add(1)
}

func (s *stats) fail() {
	s.processed.Add(1)
	s.failures.Add(1)
}

type idempotencyCache struct {
	mu  sync.Mutex
	m   map[string]time.Time
	ttl time.Duration
}

func newIdempotencyCache(ttl time.Duration) *idempotencyCache {
	c := &idempotencyCache{m: make(map[string]time.Time), ttl: ttl}
	go c.cleanupLoop()
	return c
}

func (c *idempotencyCache) shouldSkipProcessed(key string) bool {
	if key == "" {
		return false
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if t, ok := c.m[key]; ok && time.Since(t) < c.ttl {
		return true
	}
	return false
}

func (c *idempotencyCache) markProcessed(key string) {
	if key == "" {
		return
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	c.m[key] = time.Now()
}

func (c *idempotencyCache) cleanupLoop() {
	t := time.NewTicker(5 * time.Minute)
	defer t.Stop()
	for range t.C {
		c.mu.Lock()
		now := time.Now()
		for k, v := range c.m {
			if now.Sub(v) > c.ttl {
				delete(c.m, k)
			}
		}
		c.mu.Unlock()
	}
}

// Run starter MQTT-consumer, rapport-scheduler og let HTTP-stats.
func Run() error {
	_ = godotenv.Load(".env")

	cfg, err := LoadConfig()
	if err != nil {
		return err
	}

	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()

	if cfg.DiscordBotToken == "" {
		log.Print("Discord er slået fra, da der ikke er angivet et bot-token")
		mux := http.NewServeMux()
		mux.HandleFunc("/health", func(w http.ResponseWriter, _ *http.Request) {
			_, _ = w.Write([]byte("disabled"))
		})
		server := &http.Server{Addr: cfg.MetricsAddr, Handler: mux, ReadHeaderTimeout: 5 * time.Second}
		go func() { <-ctx.Done(); _ = server.Close() }()
		if err := server.ListenAndServe(); err != http.ErrServerClosed {
			return err
		}
		return nil
	}

	pool, err := openPool(ctx, cfg)
	if err != nil {
		return fmt.Errorf("postgres: %w", err)
	}
	defer pool.Close()

	dg, err := discordgo.New("Bot " + cfg.DiscordBotToken)
	if err != nil {
		return fmt.Errorf("discord session: %w", err)
	}

	// Gateway: online-status + slash-kommandoer (InteractionCreate).
	dg.Identify.Intents = discordgo.IntentsGuilds
	dg.AddHandler(onReadyRegisterSlashCommands)
	dg.AddHandler(newSlashInteractionHandler(pool))

	if err := dg.Open(); err != nil {
		return fmt.Errorf("discord gateway: %w", err)
	}
	defer func() {
		if cerr := dg.Close(); cerr != nil {
			log.Printf("discord gateway luk: %v", cerr)
		}
	}()

	st := &stats{}
	idem := newIdempotencyCache(24 * time.Hour)

	mux := http.NewServeMux()
	mux.HandleFunc("/health", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodGet {
			http.Error(w, "method not allowed", http.StatusMethodNotAllowed)
			return
		}
		if err := pool.Ping(r.Context()); err != nil {
			http.Error(w, "db unhealthy", http.StatusServiceUnavailable)
			return
		}
		w.WriteHeader(http.StatusOK)
		_, _ = w.Write([]byte("ok"))
	})
	mux.HandleFunc("/stats", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(map[string]any{
			"eventsProcessed": st.processed.Load(),
			"eventsFailed":    st.failures.Load(),
			"discordSendsOK":  st.discordOK.Load(),
		})
	})
	srv := &http.Server{Addr: cfg.MetricsAddr, Handler: mux}
	go func() {
		log.Printf("discord-worker metrics på %s (/health, /stats)", cfg.MetricsAddr)
		if err := srv.ListenAndServe(); err != nil && err != http.ErrServerClosed {
			log.Printf("http server: %v", err)
		}
	}()
	go func() {
		<-ctx.Done()
		_ = srv.Shutdown(context.Background())
	}()

	go runReportSchedulerLoop(ctx, pool, dg, st)

	opts := mqtt.NewClientOptions()
	opts.AddBroker(fmt.Sprintf("tcp://%s:%s", cfg.MqttHost, cfg.MqttPort))
	opts.SetClientID(fmt.Sprintf("uptimedaddy-discord-%d", time.Now().UnixNano()))
	opts.SetKeepAlive(60)
	opts.SetAutoReconnect(true)
	opts.SetConnectRetry(true)
	opts.SetConnectRetryInterval(5 * time.Second)
	opts.SetOrderMatters(false)

	opts.OnConnect = func(c mqtt.Client) {
		log.Println("mqtt: forbundet")
		if t := c.Subscribe(topicNotificationEvents, 1, mqttMessageHandler(pool, dg, st, idem)); t.Wait() && t.Error() != nil {
			log.Printf("mqtt subscribe %s: %v", topicNotificationEvents, t.Error())
		}
		if t := c.Subscribe(topicReportRequests, 1, mqttMessageHandler(pool, dg, st, idem)); t.Wait() && t.Error() != nil {
			log.Printf("mqtt subscribe %s: %v", topicReportRequests, t.Error())
		}
	}

	client := mqtt.NewClient(opts)
	if t := client.Connect(); t.Wait() && t.Error() != nil {
		return fmt.Errorf("mqtt connect: %w", t.Error())
	}
	defer client.Disconnect(250)

	log.Println("discord-worker kører (Ctrl+C for stop)")
	<-ctx.Done()
	log.Println("discord-worker stopper...")
	return nil
}

func mqttMessageHandler(pool *pgxpool.Pool, dg *discordgo.Session, st *stats, idem *idempotencyCache) mqtt.MessageHandler {
	return func(client mqtt.Client, msg mqtt.Message) {
		ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
		defer cancel()

		var probe struct {
			EventType string `json:"eventType"`
		}
		if err := json.Unmarshal(msg.Payload(), &probe); err != nil {
			log.Printf("mqtt: ugyldig json: %v", err)
			st.fail()
			return
		}

		switch probe.EventType {
		case "incident":
			var ev incidentDelivery
			if err := json.Unmarshal(msg.Payload(), &ev); err != nil || ev.IdempotencyKey == "" {
				st.fail()
				return
			}
			err := deliverIncident(ctx, pool, dg, ev)
			receipt := map[string]any{"idempotencyKey": ev.IdempotencyKey, "success": err == nil}
			if err != nil {
				st.fail()
				receipt["error"] = "Discord kunne ikke modtage beskeden."
			} else {
				st.ok()
			}
			body, _ := json.Marshal(receipt)
			client.Publish("uptime/discord/incident_receipts", 1, false, body)
		case "monitor_status":
			var ev monitorStatusNotificationEvent
			if err := json.Unmarshal(msg.Payload(), &ev); err != nil {
				log.Printf("monitor_status parse: %v", err)
				st.fail()
				return
			}
			if idem.shouldSkipProcessed(ev.IdempotencyKey) {
				return
			}
			if err := handleMonitorStatus(ctx, pool, dg, ev); err != nil {
				log.Printf("monitor_status: %v", err)
				st.fail()
				return
			}
			st.ok()
			idem.markProcessed(ev.IdempotencyKey)
		case "report_request":
			var ev discordReportRequestEvent
			if err := json.Unmarshal(msg.Payload(), &ev); err != nil {
				log.Printf("report_request parse: %v", err)
				st.fail()
				return
			}
			if idem.shouldSkipProcessed(ev.IdempotencyKey) {
				return
			}
			if err := handleReportRequest(ctx, pool, dg, ev); err != nil {
				log.Printf("report_request: %v", err)
				st.fail()
				return
			}
			st.ok()
			idem.markProcessed(ev.IdempotencyKey)
		default:
			log.Printf("mqtt: ukendt eventType %q", probe.EventType)
			st.fail()
		}
	}
}

func handleMonitorStatus(ctx context.Context, pool *pgxpool.Pool, dg *discordgo.Session, ev monitorStatusNotificationEvent) error {
	pathID := ev.MonitorPathID
	if pathID == 0 {
		pathID = ev.WebsiteID
	}
	ch, err := resolveChannelForWebsite(ctx, pool, pathID)
	if err != nil {
		return err
	}

	title := "🔴 Nedetid"
	if ev.Status == "up" {
		title = "🟢 Genoprettet"
	}

	urlLead := "**URL:**"
	if fv := EmojiFavicon(); fv != "" {
		urlLead = fv + " **URL:**"
	}
	body := fmt.Sprintf(
		"%s\n%s %s\n**Sti-id:** %d\n**Status:** %s → %s (HTTP %d)\n**Responstid:** %.0f ms\n",
		BrandLine(title),
		urlLead,
		ev.WebsiteURL,
		pathID,
		ev.PrevStatus,
		ev.Status,
		ev.StatusCode,
		ev.TotalTimeMs,
	)

	if ev.Status == "up" && ev.DowntimeDurationMs != nil && *ev.DowntimeDurationMs > 0 {
		body += fmt.Sprintf("**Nedetid:** %s\n", formatDowntimeDa(*ev.DowntimeDurationMs))
	} else if ev.Status == "down" {
		body += "**Nedetid:** samlet tid oplyses når servicen er oppe igen.\n"
	}

	return sendDiscordMessage(dg, ch.ChannelID, body)
}

// formatDowntimeDa laver læsevenlig dansk tekst fra nedetid i millisekunder.
// Bruger sekund-math i stedet for time.Duration alene — undgår overflow ved meget store tal (vises som absurde «t.»).
func formatDowntimeDa(ms float64) string {
	const maxReasonableMs = float64(366 * 24 * time.Hour / time.Millisecond)
	if ms != ms || ms < 0 {
		ms = 0
	}
	if ms > maxReasonableMs {
		ms = maxReasonableMs
	}

	totalSec := ms / 1000.0
	sec := int64(math.Round(totalSec))
	if sec < 1 && ms > 0 {
		sec = 1
	}

	h := sec / 3600
	sec = sec % 3600
	m := sec / 60
	s := sec % 60

	if h > 0 {
		if m == 0 {
			return fmt.Sprintf("%d t.", h)
		}
		return fmt.Sprintf("%d t. %d min.", h, m)
	}
	if m > 0 {
		if s == 0 || s < 5 {
			return fmt.Sprintf("%d min.", m)
		}
		return fmt.Sprintf("%d min. %d sek.", m, s)
	}
	return fmt.Sprintf("%d sek.", s)
}

func handleReportRequest(ctx context.Context, pool *pgxpool.Pool, dg *discordgo.Session, ev discordReportRequestEvent) error {
	var schedCh *string
	if ev.ScheduleID != nil {
		var ch *string
		err := pool.QueryRow(ctx, `SELECT channel_id FROM discord_report_schedules WHERE id = $1 AND user_id = $2`, *ev.ScheduleID, ev.WorkspaceID).Scan(&ch)
		if err == nil {
			schedCh = ch
		}
	}

	ch, err := resolveChannelForReport(ctx, pool, ev.WorkspaceID, schedCh)
	if err != nil {
		return err
	}

	title := BrandLine(fmt.Sprintf("Manuel rapport · `%s`", ev.ReportType))
	ids := ev.MonitorIDs
	if len(ids) == 0 {
		ids = ev.WebsiteIDs
	}
	embeds, err := buildSummaryReportEmbeds(ctx, pool, ev.WorkspaceID, ids, 24*time.Hour, title)
	if err != nil {
		return err
	}

	return sendDiscordRich(dg, ch.ChannelID, "", embeds)
}

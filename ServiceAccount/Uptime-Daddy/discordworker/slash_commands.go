package discordworker

import (
	"context"
	"fmt"
	"log"
	"os"
	"strings"
	"time"

	"github.com/bwmarrin/discordgo"
	"github.com/jackc/pgx/v5/pgxpool"
)

const (
	slashReport   = "daddy-report"
	slashHelp     = "daddy-help"
	slashSkudUd   = "daddy-skudud"
	devYouTubeURL = "https://youtu.be/Hbqz2iEZN10?t=248"
)

// Navne, links og videohilsen følger Frontend/Uptime-Daddy/src/util/credits.js.
var developerCredits = []struct {
	name, url, contribution string
}{
	{"Daniel", "https://github.com/Danielsteenberg-bot", "skabte det visuelle design og UptimeDaddy-figuren. Han byggede også brugerfladen i React og login i Go."},
	{"Kevin", "https://github.com/KevinNielsen00", "byggede API’et i C# og sørgede for, at målingerne blev gemt."},
	{"Kim", "https://github.com/krixzy", "byggede måletjenesten i Ruby på en Raspberry Pi og satte serveren op."},
	{"Mathias", "https://github.com/MAGS-GH", "(migs / mags) videreudvikler og driver UptimeDaddy efter H5."},
}

func onReadyRegisterSlashCommands(s *discordgo.Session, r *discordgo.Ready) {
	log.Printf("discord: klar som %s", r.User.Username)

	appID := r.User.ID
	cmds := []*discordgo.ApplicationCommand{
		{
			Name:        slashReport,
			Description: "Post a 24h uptime summary to the configured default channel (requires UptimeDaddy integration)",
		},
		{
			Name:        slashHelp,
			Description: "Show UptimeDaddy slash commands",
		},
		{
			Name:        slashSkudUd,
			Description: "Meet the developers behind UptimeDaddy and see what they built",
		},
	}

	guildID := strings.TrimSpace(os.Getenv("DISCORD_SLASH_GUILD_ID"))
	var err error
	if guildID != "" {
		_, err = s.ApplicationCommandBulkOverwrite(appID, guildID, cmds)
		if err == nil {
			log.Printf("discord: slash commands registered for guild %s (immediate)", guildID)
		}
	} else {
		_, err = s.ApplicationCommandBulkOverwrite(appID, "", cmds)
		if err == nil {
			log.Println("discord: slash commands registered globally (may take up to ~1h to appear everywhere)")
		}
	}
	if err != nil {
		log.Printf("discord: slash command registration failed: %v", err)
	}
}

func newSlashInteractionHandler(pool *pgxpool.Pool) func(*discordgo.Session, *discordgo.InteractionCreate) {
	return func(s *discordgo.Session, i *discordgo.InteractionCreate) {
		if i.Interaction == nil {
			return
		}
		if i.Type != discordgo.InteractionApplicationCommand {
			return
		}

		data := i.ApplicationCommandData()
		switch data.Name {
		case slashReport:
			handleSlashReport(s, i, pool)
		case slashHelp:
			handleSlashHelp(s, i)
		case slashSkudUd:
			handleSlashSkudUd(s, i)
		default:
			// ukendt — ignorer
		}
	}
}

func handleSlashHelp(s *discordgo.Session, i *discordgo.InteractionCreate) {
	msg := BrandLine("**UptimeDaddy**") + "\n"
	if li := EmojiLogin(); li != "" {
		msg += li + " Web-dashboard & login\n"
	}
	msg += "\n" +
		"• `/daddy-report` — 24h summary to your integration default channel.\n" +
		"• `/daddy-help` — this message.\n" +
		"• `/daddy-skudud` — meet the developers and see their contributions, GitHub profiles and video.\n\n" +
		"Configure the integration via the UptimeDaddy API (guild and channel IDs). The bot needs **Send Messages** in the target channel."
	_ = s.InteractionRespond(i.Interaction, &discordgo.InteractionResponse{
		Type: discordgo.InteractionResponseChannelMessageWithSource,
		Data: &discordgo.InteractionResponseData{
			Content: msg,
			Flags:   discordgo.MessageFlagsEphemeral,
		},
	})
}

func handleSlashSkudUd(s *discordgo.Session, i *discordgo.InteractionCreate) {
	msg := buildSkudUdMessage()
	_ = s.InteractionRespond(i.Interaction, &discordgo.InteractionResponse{
		Type: discordgo.InteractionResponseChannelMessageWithSource,
		Data: &discordgo.InteractionResponseData{
			Content: msg,
			// Ingen link-forhåndsvisning (især YouTube-video) — hele beskeden uden embeds.
			Flags: discordgo.MessageFlagsSuppressEmbeds,
		},
	})
}

func buildSkudUdMessage() string {
	head := BrandLine("[Skud ud til udviklerne](" + devYouTubeURL + ")")
	var lines []string
	for _, c := range developerCredits {
		lines = append(lines, fmt.Sprintf("• [%s](%s) %s", c.name, c.url, c.contribution))
	}
	return head + "\n\n" + strings.Join(lines, "\n")
}

func handleSlashReport(s *discordgo.Session, i *discordgo.InteractionCreate, pool *pgxpool.Pool) {
	if i.GuildID == "" {
		_ = s.InteractionRespond(i.Interaction, &discordgo.InteractionResponse{
			Type: discordgo.InteractionResponseChannelMessageWithSource,
			Data: &discordgo.InteractionResponseData{
				Content: "This command only works in a **server** where UptimeDaddy is connected.",
				Flags:   discordgo.MessageFlagsEphemeral,
			},
		})
		return
	}

	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()

	var workspaceID int64
	var defaultCh string
	err := pool.QueryRow(ctx, `
SELECT user_id, default_channel_id
FROM discord_integrations
WHERE guild_id = $1 AND enabled = TRUE
LIMIT 1`, i.GuildID).Scan(&workspaceID, &defaultCh)
	if err != nil || strings.TrimSpace(defaultCh) == "" {
		_ = s.InteractionRespond(i.Interaction, &discordgo.InteractionResponse{
			Type: discordgo.InteractionResponseChannelMessageWithSource,
			Data: &discordgo.InteractionResponseData{
				Content: "This Discord server is not linked to UptimeDaddy (or the integration is incomplete). Set up the integration and default channel via the API first.",
				Flags:   discordgo.MessageFlagsEphemeral,
			},
		})
		return
	}

	if err := s.InteractionRespond(i.Interaction, &discordgo.InteractionResponse{
		Type: discordgo.InteractionResponseDeferredChannelMessageWithSource,
		Data: &discordgo.InteractionResponseData{
			Flags: discordgo.MessageFlagsEphemeral,
		},
	}); err != nil {
		log.Printf("slash daddy-report: defer respond: %v", err)
		return
	}

	title := BrandLine(fmt.Sprintf("Slash rapport · workspace `%d`", workspaceID))
	embeds, err := buildSummaryReportEmbeds(ctx, pool, workspaceID, nil, 24*time.Hour, title)
	if err != nil {
		editSlashError(s, i, fmt.Sprintf("Could not build report: %v", err))
		return
	}

	if err := sendDiscordRich(s, strings.TrimSpace(defaultCh), "", embeds); err != nil {
		editSlashError(s, i, fmt.Sprintf("Could not post to the channel: %v", err))
		return
	}

	confirm := BrandLine(fmt.Sprintf("Report posted in <#%s>.", strings.TrimSpace(defaultCh)))
	_, err = s.InteractionResponseEdit(i.Interaction, &discordgo.WebhookEdit{Content: strPtr(confirm)})
	if err != nil {
		log.Printf("slash daddy-report: edit response: %v", err)
	}
}

func editSlashError(s *discordgo.Session, i *discordgo.InteractionCreate, msg string) {
	if i.Interaction == nil {
		return
	}
	_, err := s.InteractionResponseEdit(i.Interaction, &discordgo.WebhookEdit{Content: strPtr(msg)})
	if err != nil {
		log.Printf("slash error edit: %v", err)
	}
}

func strPtr(s string) *string {
	return &s
}

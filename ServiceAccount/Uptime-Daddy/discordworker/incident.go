package discordworker

import (
	"context"
	"errors"
	"strings"

	"github.com/bwmarrin/discordgo"
	"github.com/jackc/pgx/v5/pgxpool"
)

type incidentDelivery struct {
	IdempotencyKey string `json:"idempotencyKey"`
	WorkspaceID    int64  `json:"workspaceId"`
	ChannelID      string `json:"channelId"`
	Message        string `json:"message"`
}

// Persist receipts across process restarts. Serialize redeliveries of the same event.
func deliverIncident(ctx context.Context, pool *pgxpool.Pool, session *discordgo.Session, ev incidentDelivery) error {
	if ev.WorkspaceID <= 0 || strings.TrimSpace(ev.Message) == "" {
		return errors.New("invalid delivery")
	}
	tx, err := pool.Begin(ctx)
	if err != nil {
		return err
	}
	defer tx.Rollback(ctx)
	if _, err = tx.Exec(ctx, "SELECT pg_advisory_xact_lock(hashtext($1))", ev.IdempotencyKey); err != nil {
		return err
	}
	var sent bool
	if err = tx.QueryRow(ctx, "SELECT EXISTS(SELECT 1 FROM discord_receipts WHERE delivery_id=$1)", ev.IdempotencyKey).Scan(&sent); err != nil || sent {
		return err
	}
	var channel string
	err = tx.QueryRow(ctx, `SELECT d."Recipient"
	FROM ops_deliveries d
	JOIN discord_integrations i ON i.user_id=d."WorkspaceId" AND i.enabled
	WHERE d."WorkspaceId"=$1 AND d."Recipient"=$2 AND d."DeliveryKey"=$3
	  AND d."Channel"='discord' AND d."State"='waiting'
	  AND (d."Recipient"=i.default_channel_id OR EXISTS (
		  SELECT 1 FROM discord_monitor_subscriptions s
		  JOIN monitor_paths p ON p.id=s.monitor_path_id
		  JOIN monitors m ON m.id=p.monitor_id
		  WHERE m.user_id=i.user_id AND s.notification_enabled AND s.channel_id_override=d."Recipient"
	  ))
	FOR UPDATE OF d`, ev.WorkspaceID, ev.ChannelID, ev.IdempotencyKey).Scan(&channel)
	if err != nil {
		return err
	}
	if channel == "" {
		return errors.New("missing channel")
	}
	_, err = session.ChannelMessageSendComplex(channel, &discordgo.MessageSend{
		Content: ev.Message, AllowedMentions: &discordgo.MessageAllowedMentions{Parse: []discordgo.AllowedMentionType{}},
	}, discordgo.WithContext(ctx))
	if err != nil {
		return err
	}
	if _, err = tx.Exec(ctx, "INSERT INTO discord_receipts(delivery_id) VALUES($1)", ev.IdempotencyKey); err != nil {
		return err
	}
	return tx.Commit(ctx)
}

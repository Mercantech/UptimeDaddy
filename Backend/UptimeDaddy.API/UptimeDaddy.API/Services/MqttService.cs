using Microsoft.EntityFrameworkCore;
using MQTTnet;
using MQTTnet.Protocol;
using System.Text.Json;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;

namespace UptimeDaddy.API.Services;

public sealed class MqttService(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<MqttService> logger)
    : BackgroundService
{
    private static readonly string[] Topics = ["uptime/measurements", "uptime/ping/responses", "uptime/update_favicon",
        "uptime/discord/incident_receipts"];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var factory = new MqttClientFactory();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = factory.CreateMqttClient();
                client.ApplicationMessageReceivedAsync += async args =>
                {
                    var message = args.ApplicationMessage;
                    if (message.Retain) return;
                    try { await HandleAsync(message.Topic, message.ConvertPayloadToString(), ct); }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        logger.LogError("Kunne ikke behandle {Topic} ({Failure}).", message.Topic, e.GetType().Name);
                    }
                };
                await client.ConnectAsync(MqttPublishService.Options(configuration), ct);
                var subscriptions = factory.CreateSubscribeOptionsBuilder();
                foreach (var topic in Topics)
                    subscriptions.WithTopicFilter(f => f.WithTopic(topic).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce));
                await client.SubscribeAsync(subscriptions.Build(), ct);
                logger.LogInformation("MQTT tilsluttet og abonnementer aktiveret.");
                while (client.IsConnected) await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                logger.LogWarning("MQTT afbrudt ({Failure}). Forbinder igen.", e.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private sealed record Receipt(string IdempotencyKey, bool Success, string? Error);

    private async Task HandleAsync(string topic, string payload, CancellationToken ct)
    {
        if (payload.Length > 512_000) return;
        if (topic == "uptime/ping/responses")
        {
            var response = JsonSerializer.Deserialize<MqttPingPreviewResponseDto>(payload);
            if (!string.IsNullOrEmpty(response?.RequestId)) PingPreviewService.TryCompleteRequest(response);
            return;
        }
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        switch (topic)
        {
            case "uptime/measurements":
                var batch = JsonSerializer.Deserialize<MqttMeasurementMessageDto>(payload);
                if (batch is not { Version: 2, Pages.Count: > 0 and <= 256 }) return;
                var alerts = scope.ServiceProvider.GetRequiredService<MonitorStatusAlertService>();
                foreach (var page in batch.Pages.OrderBy(p => p.MeasuredAt))
                {
                    await SaveAsync(db, alerts, page, ct);
                    db.ChangeTracker.Clear();
                }
                break;
            case "uptime/update_favicon":
                var icon = JsonSerializer.Deserialize<MqttFaviconUpdateDto>(payload);
                if (icon?.Favicon is not { Length: > 0 and < 180000 }) return;
                var monitor = await db.Monitors.FirstOrDefaultAsync(m => m.Id == icon.MonitorId &&
                    m.Paths.Any(p => p.Id == icon.PathId && p.ConfigVersion == icon.ConfigVersion), ct);
                if (monitor != null)
                {
                    monitor.FaviconBase64 = icon.Favicon;
                    await db.SaveChangesAsync(ct);
                }
                break;
            case "uptime/discord/incident_receipts":
                var receipt = JsonSerializer.Deserialize<Receipt>(payload, CheckOptions.Json);
                if (receipt?.IdempotencyKey is { Length: > 0 })
                    await OperationsDelivery.AcknowledgeAsync(db, receipt.IdempotencyKey, receipt.Success, receipt.Error, ct);
                break;
        }
    }

    internal static async Task SaveAsync(AppDbContext db, MonitorStatusAlertService alerts,
        MqttPageDto page, CancellationToken ct)
    {
        var received = page.MeasuredAt.UtcDateTime;
        var response = page.Response;
        if (page.SampleId == Guid.Empty || response?.Succeeded == null || received == default ||
            received > DateTime.UtcNow.AddSeconds(30) || response.TotalTime < 0 || !double.IsFinite(response.TotalTime))
            return;

        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({page.Id})", ct);
        var path = await db.MonitorPaths.Include(p => p.Monitor).FirstOrDefaultAsync(p =>
            p.Id == page.Id && p.MonitorId == page.MonitorId && p.CheckType != "heartbeat" &&
            !p.Pauses.Any(a => a.EndedAt == null) &&
            !db.Workspaces.Any(w => w.Id == p.Monitor.UserId && w.ClosedAt != null), ct);
        if (path == null || path.ConfigVersion != page.ConfigVersion ||
            await db.Measurements.AnyAsync(m => m.SampleId == page.SampleId, ct)) return;
        var historical = await db.Measurements.AnyAsync(m => m.MonitorPathId == page.Id && m.CreatedAt >= received, ct);
        var sample = new Measurement
        {
            MonitorPathId = page.Id, SampleId = page.SampleId, ConfigVersion = page.ConfigVersion,
            IntervalSeconds = path.Monitor.IntervalTime, CreatedAt = received,
            StatusCode = int.TryParse(response.Status, out var code) ? code : 0,
            DnsLookupMs = response.DnsLookup, ConnectMs = response.ConnectToPage,
            TlsHandshakeMs = response.TlsHandShake, TimeToFirstByteMs = response.TimeToFirstByte,
            TotalTimeMs = response.TotalTime, KeywordMatched = response.KeywordMatched,
            Succeeded = response.Succeeded, ErrorReason = response.ErrorReason?[..Math.Min(response.ErrorReason.Length, 512)],
            Observation = response.Observation?[..Math.Min(response.Observation.Length, 512)]
        };
        db.Measurements.Add(sample);
        if (!historical && response.SslExpiresAt.HasValue)
        {
            path.Monitor.SslExpiresAt = response.SslExpiresAt.Value.UtcDateTime;
            await SslExpiryAlertService.QueueAsync(db,path,DateTime.UtcNow,ct);
        }
        await db.SaveChangesAsync(ct);
        if (!historical) await alerts.ProcessNewMeasurementsAsync(db, [sample], ct);
        if (tx != null) await tx.CommitAsync(ct);
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MQTTnet;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;
using WebPush;

namespace UptimeDaddy.API.Operations;

public static class OperationsRegistration
{
    public static IServiceCollection AddUptimeOperations(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(sp => new PushIdentity(configuration, sp.GetRequiredService<ILogger<PushIdentity>>()));
        services.AddScoped<OperationsDelivery>();
        services.AddHostedService<OperationsWorker>();
        return services;
    }
}

internal sealed class OperationsWorker(IServiceScopeFactory factory, ILogger<OperationsWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTime.UtcNow;
                await Maintenance.EvaluateAsync(db, now, stoppingToken);
                await Maintenance.CheckDutyAsync(db, now, stoppingToken);
                var jobs = await db.AlertDeliveries.AsNoTracking().Where(d =>
                    (d.State == "pending" || d.State == "sending" || d.State == "waiting") && d.DueAt <= now)
                    .OrderBy(d => d.DueAt).ThenBy(d => d.Id).Take(120).Select(d => d.Id).ToListAsync(stoppingToken);
                await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = stoppingToken },
                    async (id, ct) =>
                    {
                        try
                        {
                            await using var child = factory.CreateAsyncScope();
                            await child.ServiceProvider.GetRequiredService<OperationsDelivery>().DispatchAsync(id, ct);
                        }
                        catch (DbUpdateConcurrencyException) { /* Another worker, transfer or acknowledgement won. */ }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        { log.LogWarning("Levering {Id} afventer nyt forsøg ({Type}).", id, ex.GetType().Name); }
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { log.LogWarning("Opdateringen af vagter og leveringer gentages ({Type}).", ex.GetType().Name); }
        }
    }
}

public record DeviceSubscription(string Endpoint, string P256dh, string Auth);
public sealed class OperationsDelivery(AppDbContext db, IConfiguration config, IDataProtectionProvider provider,
    IEmailService mail, ISubscriberNotifier subscribers, PushIdentity push)
{
    internal IDataProtector Protector => provider.CreateProtector("UptimeDaddy.Operations.v1");
    internal string? PublicKey => push.Credentials?.PublicKey;

    public static async Task AcknowledgeAsync(AppDbContext db, string idempotencyKey, bool success, string? error,
        CancellationToken ct = default)
    {
        var job = await db.AlertDeliveries.SingleOrDefaultAsync(d => d.DeliveryKey == idempotencyKey &&
            d.Channel == "discord" && d.State == "waiting", ct);
        if (job == null) return;
        if (success) Sent(job);
        else Failed(job, "Discord afviste beskeden. Kontrollér kanal og rettigheder.");
        await db.SaveChangesAsync(ct);
    }

    private static void Sent(AlertDelivery job)
    {
        job.State = "sent";
        job.SentAt = DateTime.UtcNow;
        job.Failure = null;
        job.Version++;
    }
    private static void Failed(AlertDelivery job, string message)
    {
        job.Failure = message;
        job.State = job.Attempts >= 3 ? "failed" : "pending";
        job.DueAt = DateTime.UtcNow.AddSeconds(15 * job.Attempts);
        job.Version++;
    }

    private async Task ExpandAsync(AlertDelivery parent, Incident? issue, DutyPlan plan, CancellationToken ct)
    {
        var step = JsonSerializer.Deserialize<AlertStep>(parent.Recipient, DutyPlan.Json)!;
        var members = await AlertQueue.Members(db, parent.WorkspaceId, ct);
        var ids = parent.Kind == "test" && step.ActorId is long tester
            ? [tester] : plan.Recipients(step, DateTime.UtcNow, members);
        var channelSet = new HashSet<(string, string)>();
        foreach (var channel in step.Channels.Distinct())
        {
            if (channel is "discord")
            {
                var integration = await db.DiscordIntegrations.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.UserId == parent.WorkspaceId && x.Enabled, ct);
                if (integration != null && plan.Steps.Length == 0 && issue != null)
                {
                    var pathIds = issue.Impacts.Select(i => i.PathId).ToArray();
                    var overrides = await db.DiscordMonitorSubscriptions.AsNoTracking()
                        .Where(x => pathIds.Contains(x.MonitorPathId) && x.NotificationEnabled)
                        .Select(x => x.ChannelIdOverride).Distinct().ToListAsync(ct);
                    foreach (var target in overrides) channelSet.Add((channel, target ?? integration.DefaultChannelId));
                }
                else if (integration != null || plan.Steps.Length > 0) channelSet.Add((channel, integration?.DefaultChannelId ?? ""));
            }
            else if (channel == "webhook") channelSet.Add((channel, ""));
            else
            {
                if (ids.Length == 0) channelSet.Add((channel, ""));
                foreach (var actor in ids)
                {
                    if (channel == "push")
                    {
                        var devices = await db.PushDevices.Where(d => d.ActorId == actor).Select(d => d.Id).ToListAsync(ct);
                        if (devices.Count == 0) channelSet.Add((channel, $"{actor}/0"));
                        foreach (var device in devices) channelSet.Add((channel, $"{actor}/{device}"));
                    }
                    else channelSet.Add((channel, actor.ToString()));
                }
            }
        }
        foreach (var (channel, recipient) in channelSet)
        {
            var key = WorkspaceAccess.Digest($"{parent.DeliveryKey}|{channel}|{recipient}");
            db.AlertDeliveries.Add(new AlertDelivery
            {
                WorkspaceId = parent.WorkspaceId, IncidentId = parent.IncidentId, DeliveryKey = key,
                Channel = channel, Recipient = recipient, DueAt = DateTime.UtcNow, Deadline = parent.Deadline,
                Kind = parent.Kind, Message = parent.Message
            });
        }
        parent.State = "expanded";
        parent.Version++;
        await db.SaveChangesAsync(ct);
    }

    public async Task DispatchAsync(long id, CancellationToken ct)
    {
        var job = await db.AlertDeliveries.SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job == null || job.DueAt > DateTime.UtcNow || job.State is not ("pending" or "waiting" or "sending")) return;
        var ws = job.WorkspaceId;
        var current = job.IncidentId == null ? null :
            await db.Incidents.AsNoTracking().Include(i => i.Impacts).SingleOrDefaultAsync(i =>
                i.Id == job.IncidentId && i.WorkspaceId == ws, ct);
        if ((job.IncidentId != null && current == null) ||
            job.Kind == "alarm" && (current?.OwnerId != null || current?.RecoveredAt != null) ||
            job.Kind == "handover" && (current?.HandoverTo == null || current.RecoveredAt != null) ||
            !await db.Workspaces.AnyAsync(w => w.Id == ws && w.ClosedAt == null, ct))
        {
            job.State = "cancelled";
            job.Version++;
            await db.SaveChangesAsync(ct);
            return;
        }
        var settings = await db.OperationsSettings.FindAsync([ws], ct);
        if (job.Channel == "step")
        {
            await ExpandAsync(job, current, DutyPlan.Read(settings), ct);
            return;
        }
        if (job.Attempts >= 3)
        {
            Failed(job, "Ingen kvittering inden fristen.");
            await db.SaveChangesAsync(ct);
            return;
        }
        job.Attempts++;
        job.State = job.Channel == "discord" ? "waiting" : "sending";
        job.DueAt = DateTime.UtcNow.AddMinutes(1);
        job.Version++;
        await db.SaveChangesAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var token = limit.Token;
            var url = $"/incidents/{job.IncidentId}?workspace={ws}";
            if (job.IncidentId == null) url = "/on-call";
            var absolute = (config["Site:PublicBaseUrl"] ?? "").TrimEnd('/') + url;
            var message = job.Message.Length == 0 ? "Nedbrud · afventer ansvar" : job.Message;
            if (current != null && job.Channel != "subscribers")
            {
                var remaining = current.Impacts.Where(p => p.RecoveredAt == null).Select(p => p.Label).Distinct().ToList();
                var affected = remaining.Count == 0 ? current.Title : string.Join(", ", remaining.Take(5)) +
                    (remaining.Count > 5 ? $" og {remaining.Count - 5} andre" : "");
                message += $" · {affected} · #{current.Id}";
            }
            if (job.Channel == "subscribers")
            {
                var parts = message.Split('\n', 2);
                await subscribers.NotifyAsync(ws, job.Recipient.Split(',').Select(long.Parse).ToArray(),
                    parts[0], parts[1], job.DeliveryKey, token);
            }
            else if (job.Channel == "discord")
            {
                if (string.IsNullOrEmpty(job.Recipient)) throw new InvalidOperationException();
                await DiscordAsync(job, $"{message}\n{absolute}", token);
                return; // Only the Go worker can acknowledge a Discord delivery.
            }
            else if (job.Channel == "webhook")
            {
                var webhook = Protector.Unprotect(settings!.ProtectedWebhook!);
                using var result = await Outbound.PostAsJsonAsync(webhook, new
                {
                    eventId = job.DeliveryKey, job.Kind, job.IncidentId, workspaceId = ws,
                    severity = current?.Severity, message, url = absolute, occurredAt = job.Deadline
                }, token);
                result.EnsureSuccessStatusCode();
            }
            else
            {
                var parts = job.Recipient.Split('/');
                if (!long.TryParse(parts[0], out var userId) ||
                    !await db.Memberships.AnyAsync(m => m.WorkspaceId == ws && m.ActorId == userId &&
                        (m.Role != "viewer" || job.Kind == "test"), token) ||
                    job.Kind == "handover" && current?.HandoverTo != userId)
                {
                    job.State = "cancelled";
                    job.Version++;
                    await db.SaveChangesAsync(ct);
                    return;
                }
                if (job.Channel == "email")
                {
                    if (job.Kind != "test" && await db.EmailNotificationPreferences.AnyAsync(p => p.UserId == ws && !p.Enabled, token))
                    {
                        job.State = "cancelled";
                        job.Failure = "Arbejdsområdet har fravalgt e-mail.";
                        job.Version++;
                        await db.SaveChangesAsync(ct);
                        return;
                    }
                    if (!mail.IsConfigured) throw new InvalidOperationException();
                    var recipient = await db.Users.AsNoTracking().Where(u => u.Id == userId)
                        .Select(u => u.Email).SingleAsync(token);
                    if (recipient.EndsWith("@workspace.invalid", StringComparison.OrdinalIgnoreCase))
                        recipient = await db.AccountLinks.AsNoTracking().Where(a => a.ActorId == userId)
                            .Select(a => a.Email).SingleAsync(token);
                    if (string.IsNullOrWhiteSpace(recipient)) throw new InvalidOperationException();
                    await mail.SendAsync(new EmailMessage
                    {
                        ToAddress = recipient,
                        Subject = "UptimeDaddy · " + (job.IncidentId.HasValue ? "Hændelse #" + job.IncidentId : "Driftsbesked"),
                        HtmlBody = $"<p>{WebUtility.HtmlEncode(message)}</p><p><a href=\"{WebUtility.HtmlEncode(absolute)}\">Åbn i UptimeDaddy</a></p>"
                    }, token);
                }
                else if (job.Channel == "push")
                {
                    var deviceId = long.Parse(parts[1]);
                    var device = await db.PushDevices.SingleAsync(d => d.Id == deviceId && d.ActorId == userId, token);
                    var dto = JsonSerializer.Deserialize<DeviceSubscription>(Protector.Unprotect(device.ProtectedSubscription))!;
                    var subscription = new PushSubscription(dto.Endpoint, dto.P256dh, dto.Auth);
                    var vapid = push.Credentials ?? throw new InvalidOperationException();
                    using var client = new WebPushClient();
                    await client.SendNotificationAsync(subscription, JsonSerializer.Serialize(new
                        { message, url, tag = job.DeliveryKey }), vapid, token);
                }
                else throw new InvalidOperationException();
            }
            Sent(job);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Failed(job, job.Channel switch
            {
                "push" => "Kontrollér enhedstilmelding, browserens tilladelse og Web Push.",
                "email" => "Kontrollér mailadresse og SMTP.",
                "discord" => "Kontrollér Discord-kanal og MQTT.",
                "webhook" => "Webhook svarede ikke med succes.",
                _ => "Beskeden kunne ikke afleveres."
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task DiscordAsync(AlertDelivery job, string message, CancellationToken ct)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        var options = new MqttClientOptionsBuilder().WithTcpServer(config["Mqtt:Host"] ?? "mqtt",
            config.GetValue("Mqtt:Port", 1883)).Build();
        await client.ConnectAsync(options, ct);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventType = "incident", idempotencyKey = job.DeliveryKey, workspaceId = job.WorkspaceId,
            incidentId = job.IncidentId ?? 0, channelId = job.Recipient, message
        });
        await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic("uptime/discord/notification_events")
            .WithPayload(payload).WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
        await client.DisconnectAsync(cancellationToken: ct);
    }

    internal static bool ValidHttps(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u)
        && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0 && u.HostNameType == UriHostNameType.Dns;

    internal static bool ValidPushEndpoint(string? url)
    {
        if (!ValidHttps(url)) return false;
        var host = new Uri(url!).IdnHost;
        return host is "fcm.googleapis.com" or "updates.push.services.mozilla.com" or "web.push.apple.com" ||
            host.EndsWith(".notify.windows.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".push.services.mozilla.com", StringComparison.OrdinalIgnoreCase);
    }

    // Resolve only at connect time and pin the socket to the address we validated.
    private static readonly HttpClient Outbound = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (ctx, token) =>
        {
            var addrs = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
            var remote = addrs.FirstOrDefault(ip =>
            {
                var a = ip.GetAddressBytes();
                return a[0] is > 0 and < 224 and not 10 and not 127 &&
                    !(a[0] == 169 && a[1] == 254 || a[0] == 172 && a[1] is >= 16 and <= 31 ||
                        a[0] == 192 && a[1] is 168 or 0 || a[0] == 100 && a[1] is >= 64 and <= 127 ||
                        a[0] == 198 && a[1] is 18 or 19);
            }) ?? throw new HttpRequestException();
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(remote, ctx.DnsEndPoint.Port, token);
                return new NetworkStream(socket, true);
            }
            catch { socket.Dispose(); throw; }
        }
    }) { MaxResponseContentBufferSize = 64 * 1024 };
}

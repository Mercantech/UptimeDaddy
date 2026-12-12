using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;

namespace UptimeDaddy.API.Operations;

public record Dependency(long MonitorId, long DependsOn);
public record DutyOverride(long ActorId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public record AlertStep(int Minutes, string Target, string[] Channels, int Severity = 0, long? ActorId = null);
public sealed class DutyPlan
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string TimeZone { get; set; } = "Europe/Copenhagen";
    public DateOnly Anchor { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public int RotationDays { get; set; } = 7;
    public TimeOnly Start { get; set; } = new(8, 0);
    public TimeOnly End { get; set; } = new(8, 0);
    public int[] Days { get; set; } = [1, 2, 3, 4, 5, 6, 0];
    public long[] Rotation { get; set; } = [];
    public DutyOverride[] Overrides { get; set; } = [];
    public Dependency[] Dependencies { get; set; } = [];
    public AlertStep[] Steps { get; set; } = [];
    public int Severity { get; set; } = 2;

    internal static DutyPlan Read(OperationsSettings? settings) =>
        settings == null ? new() : JsonSerializer.Deserialize<DutyPlan>(settings.Policy, Json) ?? new();

    public string? Validate(HashSet<long> members, HashSet<long> monitors)
    {
        if (string.IsNullOrWhiteSpace(TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out _))
            return "Vælg en gyldig tidszone.";
        if (Severity is < 1 or > 3 || RotationDays is < 1 or > 365 || Days == null || Days.Any(d => d < 0 || d > 6)
            || Rotation == null || Rotation.Any(id => !members.Contains(id)) || Rotation.Length > 100)
            return "Kontrollér vagternes medlemmer, intervaller og ugedage.";
        if (Overrides == null || Overrides.Length > 100 || Overrides.Any(o => o == null || o.StartsAt >= o.EndsAt || !members.Contains(o.ActorId)))
            return "En afløser skal have gyldig start og slutning.";
        var shifts = Overrides.OrderBy(s => s.StartsAt).ToArray();
        if (shifts.Zip(shifts.Skip(1)).Any(pair => pair.First.EndsAt > pair.Second.StartsAt))
            return "To afløsere kan ikke have samme tidsrum.";
        if (Dependencies == null || Dependencies.Length > 500 || Dependencies.Any(d => d == null || d.MonitorId == d.DependsOn ||
            !monitors.Contains(d.MonitorId) || !monitors.Contains(d.DependsOn)))
            return "Afhængigheder skal være mellem to monitorer i samme område.";
        if (Steps == null || Steps.Length > 30 || Steps.Any(s => s == null || s.Minutes is < 0 or > 10080 ||
            s.Target is not ("duty" or "secondary" or "team" or "fixed") || s.Severity is < 0 or > 3 ||
            s.Target == "fixed" && !members.Contains(s.ActorId ?? 0) || s.Channels is not { Length: > 0 and <= 4 } ||
            s.Channels.Any(c => c is not ("email" or "discord" or "push" or "webhook"))))
            return "Kontrollér modtagere, kanaler og antal minutter ved hvert trin.";
        if (Steps.Length > 0 && Enumerable.Range(1, 3).Any(n => !Steps.Any(s => s.Minutes == 0 && (s.Severity == n || s.Severity == 0))))
            return "Hver alvorlighedsgrad skal have et trin efter 0 minutter.";
        return null;
    }

    // Work in local calendar dates, never add 24 hours to a UTC rotation boundary.
    public (long? Primary, long? Secondary) At(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(TimeZone));
        var time = TimeOnly.FromDateTime(local);
        var day = DateOnly.FromDateTime(local);
        if (Start >= End && time < End) day = day.AddDays(-1);
        var onDuty = Start == End || time.IsBetween(Start, End);
        long? primary = null, secondary = null;
        if (onDuty && Rotation.Length > 0 && Days.Contains((int)day.DayOfWeek))
        {
            var n = (int)Math.Floor((day.DayNumber - Anchor.DayNumber) / (double)RotationDays);
            var idx = ((n % Rotation.Length) + Rotation.Length) % Rotation.Length;
            primary = Rotation[idx];
            if (Rotation.Length > 1) secondary = Rotation[(idx + 1) % Rotation.Length];
        }
        var substitute = Overrides.FirstOrDefault(o => o.StartsAt <= utc && utc < o.EndsAt);
        if (substitute != null) primary = substitute.ActorId;
        if (primary == secondary) secondary = null;
        return (primary, secondary);
    }

    public HashSet<long> Related(long monitorId)
    {
        HashSet<long> ids = [monitorId];
        var pending = new Queue<long>(ids);
        while (pending.TryDequeue(out var id))
            foreach (var edge in Dependencies.Where(x => x.MonitorId == id || x.DependsOn == id))
            {
                var other = edge.MonitorId == id ? edge.DependsOn : edge.MonitorId;
                if (ids.Add(other)) pending.Enqueue(other);
            }
        return ids;
    }

    public AlertStep[] Rules(int severity) => Steps.Length == 0
        ? [new AlertStep(0, "duty", ["email", "discord"])]
        : Steps.Where(s => s.Severity == 0 || s.Severity == severity).OrderBy(s => s.Minutes).ToArray();

    public long[] Recipients(AlertStep step, DateTime due, IReadOnlyList<long> members)
    {
        var duty = At(due);
        long? target = step.Target switch {
            "fixed" => step.ActorId, "secondary" => duty.Secondary, _ => duty.Primary
        };
        if (step.Target == "team") return members.ToArray();
        if (target.HasValue && members.Contains(target.Value)) return [target.Value];
        // Uncovered shifts go to the first active owner/admin, never to a departed user.
        return members.Take(1).ToArray();
    }
}

public static class AlertQueue
{
    // Path samples have their own positive lock IDs. Use negative IDs to serialize
    // the creation of a shared incident when separate checks fail concurrently.
    internal static async Task LockWorkspace(AppDbContext db, long workspace, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({-workspace})", ct);
    }

    public static AlertDelivery Step(long workspace, DateTime due, AlertStep rule, string kind, string message = "") =>
        new() { WorkspaceId = workspace, Deadline = due, DueAt = due, Kind = kind, Message = message,
            Recipient = JsonSerializer.Serialize(rule, DutyPlan.Json) };

    public static void Enqueue(Incident incident, DutyPlan plan, DateTime? from = null)
    {
        if (incident.OwnerId != null || incident.RecoveredAt != null) return;
        var rules = plan.Rules(incident.Severity);
        foreach (var rule in rules)
        {
            var due = incident.AlertAt.AddMinutes(rule.Minutes);
            if (from != null && due < from) continue;
            incident.Deliveries.Add(Step(incident.WorkspaceId, due, rule, "alarm"));
        }
    }

    public static AlertDelivery Subscribers(long workspaceId, IEnumerable<long> monitors, string title,
        string message, string key) => new() { WorkspaceId = workspaceId, Kind = "public", Channel = "subscribers",
            Recipient = string.Join(",", monitors.Distinct()), Message = title + "\n" + message,
            DeliveryKey = key, Deadline = DateTime.UtcNow, DueAt = DateTime.UtcNow };

    internal static IQueryable<Incident> Complete(AppDbContext db) =>
        db.Incidents.Include(x => x.Impacts).Include(x => x.Entries).Include(x => x.Deliveries).AsSplitQuery();

    internal static Task<List<long>> Members(AppDbContext db, long workspace, CancellationToken ct) =>
        db.Memberships.Where(m => m.WorkspaceId == workspace && m.Role != "viewer")
            .OrderBy(m => m.Role == "owner" ? 0 : m.Role == "admin" ? 1 : 2).ThenBy(m => m.ActorId)
            .Select(m => m.ActorId).ToListAsync(ct);
}

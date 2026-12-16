using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Operations;

namespace UptimeDaddy.API.Services;

public sealed class LupMonitorSync(AppDbContext db, ILupTargetPolicy targets, IMqttPublishService mqtt)
{
    private sealed record Decision(string Url, string Action, MonitorPath? Path, bool Owned, string? State = null);

    public async Task<LupSyncResponse> RunAsync(LupSyncRequest request, LupIntegrationOptions options, CancellationToken ct)
    {
        var normalized = request.Urls.Distinct(StringComparer.Ordinal)
            .Select(input => (Input: input, Url: LupTargetPolicy.PublicUrl(input))).ToArray();
        var urls = normalized.Select(t => t.Url).OfType<string>().ToHashSet(StringComparer.Ordinal);
        // DNS validation happens before obtaining any DB locks. Revalidate at the actual connection in the worker.
        var hosts = urls.Select(u => new Uri(u).Host).Distinct().ToArray();
        var permissible = new ConcurrentDictionary<string, bool>();
        await Parallel.ForEachAsync(hosts, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
            async (host, token) => permissible[host] = await targets.IsPublicAsync(host, token));

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var response = await ReconcileAsync(options, urls, permissible, request.Preview == true,
                    request.Complete == true && normalized.All(t => t.Url != null), ct);
                var results = response.Items.ToDictionary(i => i.Url, StringComparer.Ordinal);
                return response with
                {
                    Items = normalized.Select(t => t.Url == null
                        ? new LupSyncItem(t.Input, "error", null, null, "keep", false)
                        : results[t.Url] with { Url = t.Input }).ToArray()
                };
            }
            catch (Exception ex) when (attempt == 0 && db.Database.CurrentTransaction == null &&
                (ex is DbUpdateConcurrencyException ||
                 ex.GetBaseException() is PostgresException { SqlState: "23505" or "40001" or "40P01" }))
            {
                // A concurrent edit or host creation may have won. Re-read everything before deciding again.
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<long?> ResolveWorkspaceAsync(LupIntegrationOptions options, bool preview, CancellationToken ct)
    {
        var owners = await (from w in db.Workspaces
                            join m in db.Memberships on w.Id equals m.WorkspaceId
                            where w.Id == options.Personal && w.Personal && w.ClosedAt == null && m.Role == "owner"
                            select m.ActorId).ToArrayAsync(ct);
        if (owners.Length != 1 || !await db.AccountLinks.AnyAsync(l => l.ActorId == owners[0], ct))
            throw new LupWorkspaceException();
        var owner = owners[0];
        var matches = await (from w in db.Workspaces
                             join m in db.Memberships on w.Id equals m.WorkspaceId
                             where !w.Personal && w.ClosedAt == null && w.Name == "LUP" &&
                                 m.ActorId == owner && m.Role == "owner" &&
                                 (options.Workspace == null || w.Id == options.Workspace)
                             select w.Id).Take(2).ToArrayAsync(ct);
        if (matches.Length == 1) return matches[0];
        if (matches.Length > 1 || options.Workspace.HasValue) throw new LupWorkspaceException();
        // Create the workspace and owner, never select it on behalf of an interactive user.
        return preview ? null : await WorkspaceAccess.CreateSpace(db, "LUP", owner);
    }

    private static string? Address(MonitorPath path)
    {
        if (path.CheckType != "http") return null;
        var options = CheckOptions.Read(path);
        if (options.Scheme != "https" || options.Method is not ("GET" or "HEAD")) return null;
        return LupTargetPolicy.PublicUrl($"https://{path.Monitor.BaseUrl}{path.Path}");
    }

    private static bool IsOwned(MonitorPath path, long? workspace, string url) =>
        path.LupCheck is { Owned: true } origin && origin.WorkspaceId == workspace &&
        path.Monitor.UserId == workspace && origin.Url == url;

    private async Task<LupSyncResponse> ReconcileAsync(LupIntegrationOptions options, HashSet<string> urls,
        IReadOnlyDictionary<string, bool> permissible, bool preview, bool complete, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        // A single canonical snapshot owns all LUP-created checks, including during bootstrap.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(19768, 616)", ct);
        var workspace = await ResolveWorkspaceAsync(options, preview, ct);
        var visibleHosts = permissible.Keys.Where(options.CanReuse)
            .SelectMany(h => new[] { h, h + ":443" }).ToArray();
        var monitors = await db.Monitors.Where(m => m.UserId == workspace ||
                m.UserId == options.Personal && visibleHosts.Contains(m.BaseUrl.ToLower()))
            .Include(m => m.Paths).ThenInclude(p => p.Pauses)
            .Include(m => m.Paths).ThenInclude(p => p.LupCheck).AsSplitQuery().ToListAsync(ct);
        var paths = monitors.SelectMany(m => m.Paths).Select(p => (Path: p, Url: Address(p)))
            .Where(x => x.Url != null).ToArray();
        var candidates = paths.ToLookup(x => x.Url!, x => x.Path, StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        var decisions = new List<Decision>();
        var changes = new List<MonitorPath>();
        foreach (var url in urls.Order(StringComparer.Ordinal))
        {
            var uri = new Uri(url);
            var matches = candidates[url].ToArray();
            if (matches.Length > 1)
            {
                decisions.Add(new(url, "keep", null, false, "ambiguous"));
                continue;
            }
            var path = matches.SingleOrDefault();
            var owned = path != null && IsOwned(path, workspace, url);
            if (!permissible[uri.Host] && path?.LupCheck?.Url != url)
            {
                decisions.Add(new(url, "keep", null, false, "error"));
                continue;
            }
            if (path != null)
            {
                var pause = path.Pauses.SingleOrDefault(p => p.EndedAt == null);
                if (pause != null && !owned)
                {
                    decisions.Add(new(url, "keep", null, false, "ambiguous"));
                    continue;
                }
                if (!preview && path.LupCheck == null)
                    path.LupCheck = new() { WorkspaceId = path.Monitor.UserId, Url = url, LinkedAt = now };
                if (pause == null)
                {
                    decisions.Add(new(url, owned ? "keep" : "reuse", path, owned));
                    continue;
                }
                if (!preview)
                {
                    pause.EndedAt = now;
                    path.ConfigVersion++;
                    changes.Add(path);
                }
                decisions.Add(new(url, "resume", path, true, "pending"));
                continue;
            }
            var here = monitors.Where(m => m.UserId == workspace &&
                (m.BaseUrl.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) ||
                 m.BaseUrl.Equals(uri.Host + ":443", StringComparison.OrdinalIgnoreCase))).ToArray();
            if (here.Length > 1 || here.FirstOrDefault()?.Paths.Count >= 64)
            {
                decisions.Add(new(url, "keep", null, false, here.Length > 1 ? "ambiguous" : "error"));
                continue;
            }
            if (!preview)
            {
                var monitor = here.SingleOrDefault();
                if (monitor == null)
                {
                    monitor = new() { UserId = workspace!.Value, BaseUrl = uri.Host, IntervalTime = options.Interval };
                    db.Monitors.Add(monitor);
                    monitors.Add(monitor);
                }
                path = new MonitorPath
                {
                    Monitor = monitor, Path = uri.AbsolutePath, DisplayLabel = "LUP",
                    CheckOptions = JsonSerializer.Serialize(new CheckOptions { FollowRedirects = false }, CheckOptions.Json),
                    LupCheck = new() { WorkspaceId = workspace!.Value, Url = url, Owned = true, LinkedAt = now }
                };
                monitor.Paths.Add(path);
                db.MonitorPaths.Add(path);
                changes.Add(path);
            }
            decisions.Add(new(url, "create", path, true, "pending"));
        }

        // Absence is authoritative only on a complete, successful pass.
        var removed = complete && decisions.All(d => d.State is not ("error" or "ambiguous"))
            ? paths.Where(p => IsOwned(p.Path, workspace, p.Url!) && !urls.Contains(p.Url!) &&
                !p.Path.Pauses.Any(a => a.EndedAt == null)).OrderBy(p => p.Path.Id).ToArray()
            : [];
        if (!preview)
        {
            if (removed.Length > 0)
                await PauseAsync(workspace!.Value, removed.Select(p => p.Path).ToArray(), ct);
            changes.AddRange(removed.Select(p => p.Path));
            await db.SaveChangesAsync(ct);
        }

        var current = decisions.Where(d => d.State == null).Select(d => d.Path!).ToArray();
        var stats = await LoadStatsAsync(current, now, ct);
        var results = decisions.Select(d =>
        {
            if (d.State != null) return new LupSyncItem(d.Url, d.State, null, null, d.Action, d.Owned);
            var s = stats[d.Path!.Id];
            var state = s.IsUp switch { true => "online", false => "offline", _ => s.LatestAt == null ? "pending" : "unknown" };
            return new LupSyncItem(d.Url, state, s.LatestAt, s.IsUp == true ? s.LatestTotalTimeMs : null, d.Action, d.Owned,
                s.LatestAt.HasValue ? s.DowntimeSeconds : null);
        }).ToArray();
        if (tx != null) await tx.CommitAsync(ct);
        // One signal invalidates the entire worker snapshot. The database is the source of truth.
        if (changes.FirstOrDefault() is { } changed)
            await mqtt.PublishMonitorPathUpdatedAsync(workspace!.Value, changed.Id, changed.Monitor.BaseUrl,
                changed.Path, changed.Monitor.IntervalTime);
        return new(results, removed.Length, removed.Select(p => p.Url!).ToArray(), workspace);
    }

    private async Task<Dictionary<long, MonitorRollupService.Summary>> LoadStatsAsync(
        MonitorPath[] paths, DateTime now, CancellationToken ct)
    {
        if (paths.Length == 0) return [];
        var ids = paths.Select(p => p.Id).ToArray();
        var from = now.AddHours(-24);
        var samples = db.Measurements.AsNoTracking().Where(m => ids.Contains(m.MonitorPathId) && m.CreatedAt <= now)
            .Select(m => new Measurement { Id = m.Id, MonitorPathId = m.MonitorPathId, CreatedAt = m.CreatedAt,
                IntervalSeconds = m.IntervalSeconds, Succeeded = m.Succeeded, StatusCode = m.StatusCode,
                KeywordMatched = m.KeywordMatched, TotalTimeMs = m.TotalTimeMs });
        var history = await samples.Where(m => m.CreatedAt >= from).ToListAsync(ct);
        var seeds = await samples.Where(m => m.CreatedAt < from).GroupBy(m => m.MonitorPathId)
            .Select(g => g.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).First()).ToListAsync(ct);
        var groups = history.Concat(seeds).ToLookup(m => m.MonitorPathId);
        return paths.ToDictionary(p => p.Id, p =>
        {
            p.Measurements = groups[p.Id].ToList();
            return MonitorRollupService.Calculate([p], [], from, now);
        });
    }

    private async Task PauseAsync(long workspace, MonitorPath[] paths, CancellationToken ct)
    {
        // Match the worker's lock order. A pre-pause result is either committed first or rejected as obsolete.
        if (db.Database.IsNpgsql())
            foreach (var path in paths)
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({path.Id})", ct);
        await AlertQueue.LockWorkspace(db, workspace, ct);
        var at = DateTime.UtcNow;
        var ids = paths.Select(p => p.Id).ToArray();
        foreach (var path in paths)
        {
            path.Pauses.Add(new() { StartedAt = at });
            path.ConfigVersion++;
        }
        foreach (var state in await db.MonitorIncidentStates.Where(s => ids.Contains(s.MonitorPathId)).ToListAsync(ct))
            state.Initialized = false;
        var issues = await AlertQueue.Complete(db).Where(i => i.WorkspaceId == workspace && i.RecoveredAt == null &&
            i.Impacts.Any(p => ids.Contains(p.PathId) && p.RecoveredAt == null)).ToListAsync(ct);
        foreach (var issue in issues)
        {
            foreach (var part in issue.Impacts.Where(p => ids.Contains(p.PathId) && p.RecoveredAt == null))
            {
                part.RecoveredAt = at;
                issue.Record($"{part.Label} blev sat på pause af LUP. Målingen stopper her.", at: at, pathId: part.PathId);
            }
            if (issue.Impacts.Any(p => p.RecoveredAt == null)) continue;
            // End the measured interval without sending a false recovery notification.
            issue.RecoveredAt = at;
            issue.HandoverTo = null;
            issue.CancelPending(true);
            if (!issue.Published && issue.OwnerId == null) issue.ClosedAt = at;
        }
    }
}

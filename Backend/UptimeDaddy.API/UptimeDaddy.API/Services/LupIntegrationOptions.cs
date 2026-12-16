namespace UptimeDaddy.API.Services;

public sealed record LupSyncRequest(string[] Urls, bool? Complete, bool? Preview);
public sealed record LupSyncItem(string Url, string State, DateTime? CheckedAt, double? ResponseMs,
    string Action, bool Owned, double? DowntimeSeconds = null);
public sealed record LupSyncResponse(LupSyncItem[] Items, int Paused, string[] Pauses, long? WorkspaceId);
public sealed class LupWorkspaceException : Exception;

public sealed record LupIntegrationOptions(long? Workspace, long Personal, string[] Domains, int Interval)
{
    public static LupIntegrationOptions? Read(IConfiguration config)
    {
        if (!long.TryParse(config["LUP_REUSE_WORKSPACE_ID"], out var personal) || personal <= 0) return null;
        long? workspace = null;
        if (!string.IsNullOrWhiteSpace(config["LUP_WORKSPACE_ID"]))
        {
            if (!long.TryParse(config["LUP_WORKSPACE_ID"], out var id) || id <= 0 || id == personal) return null;
            workspace = id;
        }
        var domains = (config["LUP_ALLOWED_DOMAINS"] ?? "").ToLowerInvariant()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (domains.Any(host => LupTargetPolicy.PublicUrl($"https://{host}/") != $"https://{host}/" ||
            host.Contains('/') || host.Contains(':') || host.Contains('*'))) return null;
        var interval = 60;
        if (!string.IsNullOrWhiteSpace(config["LUP_INTERVAL_SECONDS"]) &&
            (!int.TryParse(config["LUP_INTERVAL_SECONDS"], out interval) || interval is < 30 or > 86400))
            return null;
        return new(workspace, personal, domains, interval);
    }

    public bool CanReuse(string host) =>
        Domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
}

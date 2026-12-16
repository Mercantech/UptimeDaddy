using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.DTOs;
using UptimeDaddy.API.Models;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers;

[ApiController, Route("api/[controller]"), Authorize]
public sealed class MonitorsController(
    AppDbContext db, IMqttPublishService mqtt, MonitorDashboardService dashboard) : ControllerBase
{
    private long WorkspaceId => long.TryParse(ControllerContext.HttpContext?.User?.FindFirst("userId")?.Value, out var id) && id > 0 ? id : 0;
    private IQueryable<SiteMonitor> Mine => db.Monitors.Where(m => m.UserId == WorkspaceId && WorkspaceId > 0);
    private BadRequestObjectResult Invalid(string message) => BadRequest(new { message });

    [HttpGet, AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get([FromServices] IConfiguration configuration, CancellationToken ct)
    {
        var key = configuration["WORKER_KEY"]?.Trim();
        if (string.IsNullOrEmpty(key) && configuration["WORKER_KEY_FILE"] is { Length: > 0 } keyFile)
        {
            try { key = (await System.IO.File.ReadAllTextAsync(keyFile, ct)).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Unauthorized(); }
        }
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32 ||
            !Request.Headers.TryGetValue("X-Worker-Key", out var supplied) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(supplied.ToString())))
            return Unauthorized();

        var paths = await db.MonitorPaths.AsNoTracking().Include(p => p.Monitor).Include(p => p.LupCheck)
            .Where(p => p.CheckType != "heartbeat" && !p.Pauses.Any(a => a.EndedAt == null) &&
                !db.Workspaces.Any(w => w.Id == p.Monitor.UserId && w.ClosedAt != null)).ToListAsync(ct);
        return Ok(paths.Select(CheckTask.From));
    }

    [HttpGet("mine"), HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard([FromQuery] int hours = 24, CancellationToken ct = default)
    {
        if (WorkspaceId == 0) return Unauthorized();
        if (hours is < 1 or > 744) return Invalid("Vælg en periode mellem 1 og 744 timer.");
        return Ok(await dashboard.GetDashboardMonitorsAsync(WorkspaceId, ct, hours));
    }

    [HttpGet("{id:long}/favicon")]
    public async Task<IActionResult> GetFavicon(long id)
    {
        var icon = await Mine.AsNoTracking().Where(m => m.Id == id)
            .Select(m => m.FaviconBase64).FirstOrDefaultAsync();
        if (string.IsNullOrWhiteSpace(icon)) return NotFound();
        try { return File(Convert.FromBase64String(icon), "image/x-icon"); }
        catch (FormatException) { return NotFound(); }
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> GetById(long id, [FromQuery] int hours = 24, CancellationToken ct = default)
    {
        if (hours is < 1 or > 744) return Invalid("Vælg en periode mellem 1 og 744 timer.");
        if (WorkspaceId == 0) return Unauthorized();
        var data = await dashboard.GetDashboardMonitorsAsync(WorkspaceId, ct, hours, id);
        return data.Count == 0 ? NotFound() : Ok(data[0]);
    }

    [HttpPost("ping")]
    public async Task<IActionResult> PreviewPing([FromBody] PingPreviewRequestDto request,
        [FromServices] PingPreviewService preview, CancellationToken ct)
    {
        if (WorkspaceId == 0) return Unauthorized();
        var input = new CreateMonitorDto { BaseUrl = request.Url, IntervalTime = request.IntervalTime, Paths = [request] };
        if (Normalize(input) is { } problem) return Invalid(problem);
        if (request.CheckType == "heartbeat")
        {
            var due = DateTime.UtcNow.AddSeconds(input.IntervalTime);
            return Ok(new { heartbeatDueAt = due, heartbeatDeadlineAt = due.AddSeconds(request.Options.GraceSeconds) });
        }
        var task = new CheckTask(0, 0, request.Options.Scheme + "://" + input.BaseUrl + request.Path,
            input.IntervalTime, request.CheckType, request.Options, request.Keyword, request.KeywordMustContain, 0, false);
        try
        {
            var result = await preview.SendPreviewPingAsync(task, ct);
            if (result == null) return StatusCode(503, new { message = "Måletjenesten svarer ikke." });
            return Ok(new
            {
                result.RequestId, result.Path, result.Succeeded, result.ErrorReason, result.Observation,
                statusCode = int.TryParse(result.Status, out var code) ? code : 0,
                dnsLookupMs = result.DnsLookup, connectMs = result.ConnectToPage,
                tlsHandshakeMs = result.TlsHandShake, timeToFirstByteMs = result.TimeToFirstByte,
                totalTimeMs = result.TotalTime, result.KeywordMatched, result.SslExpiresAt
            });
        }
        catch (OperationCanceledException) { return StatusCode(408, new { message = "Testen overskred tidsgrænsen." }); }
        catch (InvalidOperationException) { return StatusCode(503, new { message = "Måletjenesten er utilgængelig." }); }
    }

    private static string? Normalize(CreateMonitorDto input)
    {
        var target = input.BaseUrl?.Trim();
        if (string.IsNullOrEmpty(target) || target.Length > 2048) return "Angiv et domæne eller jobnavn.";
        if (input.IntervalTime is < 5 or > 2678400) return "Vælg et interval mellem 5 sekunder og 31 dage.";
        if (input.Paths.Any(p => p == null || p.Options == null || p.Path == null))
            return "Et tjek mangler en gyldig sti eller indstilling.";
        if (input.Paths.Count > 64) return "Der kan højst være 64 tjek pr. monitor.";
        if (input.Paths.Count == 0) input.Paths.Add(new());
        if (input.Paths.All(x => x.CheckType == "heartbeat"))
        {
            if (target.Length > 150 || target.Any(char.IsControl)) return "Angiv et kort jobnavn.";
            input.BaseUrl = target;
        }
        else
        {
            var address = target.Contains("://") ? target : "https://" + target;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                target.Contains('\\') || target.Any(char.IsControl))
                return "Angiv en gyldig adresse uden loginoplysninger eller fragment.";
            input.BaseUrl = uri.Authority.ToLowerInvariant();
            foreach (var item in input.Paths)
            {
                if (item.Path is "/" or "" && uri.PathAndQuery != "/") item.Path = uri.PathAndQuery;
                if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) item.Options.Scheme = "http";
            }
        }
        var labels = new HashSet<(string Path, string Label)>();
        foreach (var item in input.Paths)
        {
            if (item.Options.Validate(item.CheckType, item.Keyword) is { } error) return error;
            var path = item.Path.Trim();
            if (path.Length > 2048 || path.Any(char.IsControl) || path.Contains('\\') || path.Contains('#'))
                return "Stien må ikke indeholde kontroltegn, fragment eller omvendt skråstreg.";
            item.Path = item.CheckType is "http" or "api" ? "/" + path.TrimStart('/') : "/";
            item.DisplayLabel = item.DisplayLabel?.Trim();
            if (item.DisplayLabel?.Length > 120) return "Navnet må højst være 120 tegn.";
            if (!labels.Add((item.Path, item.DisplayLabel?.ToLowerInvariant() ?? "")))
                return "Giv tjek på samme sti forskellige navne.";
            if (item.CheckType is not ("http" or "api") || string.IsNullOrEmpty(item.Keyword)) item.Keyword = null;
        }
        return null;
    }

    [HttpPost]
    public Task<IActionResult> Create([FromBody] CreateMonitorDto dto) => Save(null, dto);

    [HttpPut("{id:long}")]
    public Task<IActionResult> Update(long id, [FromBody] CreateMonitorDto dto) => Save(id, dto);

    private static CreateMonitorPathDto Edit(MonitorPath p) => new()
    {
        Id = p.Id, Path = p.Path, DisplayLabel = p.DisplayLabel, ConfigVersion = p.ConfigVersion,
        CheckType = p.CheckType, Options = CheckOptions.Read(p), Keyword = p.Keyword,
        KeywordMustContain = p.KeywordMustContain
    };

    private static CreateMonitorDto Edit(SiteMonitor monitor) => new()
    {
        BaseUrl = monitor.BaseUrl, IntervalTime = monitor.IntervalTime, Paths = monitor.Paths.Select(Edit).ToList()
    };

    private async Task<IActionResult> Save(long? id, CreateMonitorDto dto)
    {
        if (dto == null) return Invalid("Angiv en monitor.");
        if (WorkspaceId == 0) return Unauthorized();
        if (dto.DeletedPathIds.Count > 0 && !User.Manager()) return Forbid();
        if (Normalize(dto) is { } problem) return Invalid(problem);
        var monitor = id == null ? new SiteMonitor { UserId = WorkspaceId } :
            await Mine.Include(m => m.Paths).SingleOrDefaultAsync(m => m.Id == id);
        if (monitor == null) return NotFound();
        if (await Mine.AnyAsync(m => m.BaseUrl == dto.BaseUrl && m.Id != id))
            return Conflict(new { message = "Monitoren findes allerede. Tilføj et tjek på den eksisterende monitor." });

        var referenced = dto.Paths.Where(p => p.Id != null).Select(p => p.Id!.Value).Concat(dto.DeletedPathIds);
        if (!referenced.Order().SequenceEqual(monitor.Paths.Select(p => p.Id).Order()))
            return Conflict(new { message = "Tjeklisten er ændret. Genindlæs monitoren før du gemmer." });
        var removed = monitor.Paths.Where(p => dto.DeletedPathIds.Contains(p.Id)).ToList();
        var addressChanged = monitor.BaseUrl != dto.BaseUrl;
        var intervalChanged = monitor.IntervalTime != dto.IntervalTime;
        if (addressChanged) { monitor.FaviconBase64 = null; monitor.SslExpiresAt = null; }
        monitor.BaseUrl = dto.BaseUrl;
        monitor.IntervalTime = dto.IntervalTime;
        if (id == null) db.Monitors.Add(monitor);
        var changed = new List<MonitorPath>();
        foreach (var item in dto.Paths)
        {
            var path = item.Id.HasValue ? monitor.Paths.Single(p => p.Id == item.Id) : new MonitorPath { Monitor = monitor };
            if (item.ConfigVersion.HasValue && item.ConfigVersion != path.ConfigVersion)
                return Conflict(new { message = "En anden har ændret tjekket. Genindlæs det før du gemmer." });
            var json = JsonSerializer.Serialize(item.Options, CheckOptions.Json);
            if (item.Id != null && !addressChanged && !intervalChanged && path.Path == item.Path &&
                path.DisplayLabel == item.DisplayLabel && path.CheckType == item.CheckType &&
                path.Keyword == item.Keyword && path.KeywordMustContain == item.KeywordMustContain &&
                path.CheckOptions == json) continue;
            if (item.Id == null) monitor.Paths.Add(path);
            else path.ConfigVersion++;
            if (item.CheckType != "heartbeat")
            {
                path.HeartbeatHash = null;
                path.LastHeartbeatAt = null;
                path.HeartbeatDueAt = null;
            }
            else if (intervalChanged && path.HeartbeatHash != null)
                path.HeartbeatDueAt = (path.LastHeartbeatAt ?? DateTime.UtcNow).AddSeconds(dto.IntervalTime);
            path.Path = item.Path;
            path.CheckType = item.CheckType;
            path.CheckOptions = json;
            path.DisplayLabel = item.DisplayLabel;
            path.Keyword = item.Keyword;
            path.KeywordMustContain = item.KeywordMustContain;
            changed.Add(path);
        }
        db.MonitorPaths.RemoveRange(removed);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Conflict(new { message = "Data er ændret. Genindlæs monitoren." }); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        { return Conflict(new { message = "Monitoren findes allerede." }); }

        if (removed.Count > 0) await mqtt.PublishMonitorPathDeletedAsync(WorkspaceId, removed[0].Id);
        if (changed.Count > 0)
        {
            // MQTT invalidates the worker cache. The protected snapshot is authoritative.
            var p = changed[0];
            await mqtt.PublishMonitorPathUpdatedAsync(WorkspaceId, p.Id, monitor.BaseUrl, p.Path,
                monitor.IntervalTime, p.Keyword, p.KeywordMustContain);
        }
        return await GetById(monitor.Id);
    }

    [HttpPost("{monitorId:long}/paths")]
    public async Task<IActionResult> AddPath(long monitorId, [FromBody] AddMonitorPathDto dto)
    {
        var monitor = await Mine.Include(m => m.Paths).SingleOrDefaultAsync(m => m.Id == monitorId);
        if (monitor == null) return NotFound();
        var edit = Edit(monitor);
        edit.Paths.Add(dto);
        return await Save(monitorId, edit);
    }

    [HttpPut("{id:long}/interval")]
    public async Task<IActionResult> UpdateInterval(long id, [FromBody] UpdateMonitorIntervalDto dto)
    {
        var monitor = await Mine.Include(m => m.Paths).SingleOrDefaultAsync(m => m.Id == id);
        if (monitor == null) return NotFound(new { message = "Monitoren blev ikke fundet." });
        var edit = Edit(monitor);
        edit.IntervalTime = dto.IntervalTime;
        return await Save(id, edit);
    }

    [HttpPut("paths/{pathId:long}")]
    public async Task<IActionResult> UpdatePath(long pathId, [FromBody] UpdateMonitorPathDto dto)
    {
        var monitor = await Mine.Include(m => m.Paths).SingleOrDefaultAsync(m => m.Paths.Any(p => p.Id == pathId));
        if (monitor == null) return NotFound();
        var edit = Edit(monitor);
        var path = edit.Paths.Single(p => p.Id == pathId);
        path.DisplayLabel = dto.DisplayLabel ?? path.DisplayLabel;
        path.Keyword = dto.Keyword ?? path.Keyword;
        path.KeywordMustContain = dto.KeywordMustContain ?? path.KeywordMustContain;
        path.CheckType = dto.CheckType ?? path.CheckType;
        path.Options = dto.Options ?? path.Options;
        path.ConfigVersion = dto.ConfigVersion ?? path.ConfigVersion;
        return await Save(monitor.Id, edit);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id)
    {
        var monitor = await Mine.Include(m => m.Paths).SingleOrDefaultAsync(m => m.Id == id);
        if (monitor == null) return NotFound();
        var firstPath = monitor.Paths.FirstOrDefault()?.Id;
        db.Monitors.Remove(monitor);
        await db.SaveChangesAsync();
        if (firstPath.HasValue) await mqtt.PublishMonitorPathDeletedAsync(WorkspaceId, firstPath.Value);
        return NoContent();
    }

    [HttpDelete("paths/{pathId:long}")]
    public async Task<IActionResult> DeletePath(long pathId)
    {
        var monitor = await Mine.Include(m => m.Paths).SingleOrDefaultAsync(m => m.Paths.Any(p => p.Id == pathId));
        if (monitor == null) return NotFound();
        if (monitor.Paths.Count <= 1) return Invalid("Behold mindst ét tjek, eller slet hele monitoren.");
        db.MonitorPaths.Remove(monitor.Paths.Single(p => p.Id == pathId));
        await db.SaveChangesAsync();
        await mqtt.PublishMonitorPathDeletedAsync(WorkspaceId, pathId);
        return NoContent();
    }

    [HttpPost("paths/{pathId:long}/heartbeat-key"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RotateKey(long pathId)
    {
        var path = await db.MonitorPaths.Include(p => p.Monitor).SingleOrDefaultAsync(p =>
            p.Id == pathId && p.CheckType == "heartbeat" && p.Monitor.UserId == WorkspaceId && WorkspaceId > 0);
        if (path == null) return NotFound();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        path.HeartbeatHash = HeartbeatService.Hash(key);
        path.HeartbeatDueAt = DateTime.UtcNow.AddSeconds(path.Monitor.IntervalTime);
        path.ConfigVersion++;
        await db.SaveChangesAsync();
        return Ok(new { key, path.HeartbeatDueAt });
    }

    [AllowAnonymous, HttpPost("/api/heartbeat")]
    public async Task<IActionResult> Receive([FromHeader(Name = "X-Heartbeat-Key")] string? key,
        [FromServices] MonitorStatusAlertService alerts, CancellationToken ct)
    {
        if (key?.Length != 64) return Unauthorized();
        return await HeartbeatService.ReceiveAsync(db, alerts, key, ct) ? NoContent() : Unauthorized();
    }
}

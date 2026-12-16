using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers;

[ApiController, AllowAnonymous, Route("api/integrations/lup")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LupIntegrationController(IConfiguration config, LupMonitorSync sync) : ControllerBase
{
    [HttpPost("sync"), EnableRateLimiting("lup-sync"), RequestSizeLimit(1024 * 1024)]
    public async Task<IActionResult> Sync(LupSyncRequest request, CancellationToken ct)
    {
        var key = config["LUP_INTEGRATION_KEY"]?.Trim();
        if (key is not { Length: >= 32 }) return NotFound();
        if (!Request.Headers.TryGetValue("X-LUP-Key", out var supplied) || supplied.Count != 1 ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(supplied[0] ?? "")))
            return Unauthorized();
        if (request.Urls == null || request.Urls.Length > 512 || request.Urls.Any(u => u is not { Length: > 0 and <= 2048 }) ||
            request.Complete == null || request.Preview == null) return BadRequest(new { error = "invalid_sync" });
        var options = LupIntegrationOptions.Read(config);
        if (options == null) return StatusCode(503, new { error = "lup_workspace_unavailable" });
        try
        {
            return Ok(await sync.RunAsync(request, options, ct));
        }
        catch (LupWorkspaceException) { return StatusCode(503, new { error = "lup_workspace_unavailable" }); }
        catch (Exception ex) when (ex is DbUpdateException or NpgsqlException or TimeoutException)
        {
            // Do not expose PostgreSQL context, addresses or the existence of another workspace.
            return StatusCode(503, new { error = "sync_unavailable" });
        }
    }
}

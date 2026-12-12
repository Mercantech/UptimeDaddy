using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UptimeDaddy.API.Data;
using UptimeDaddy.API.Services;

namespace UptimeDaddy.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class MeasurementsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly MonitorStatusAlertService _monitorStatusAlertService;

        public MeasurementsController(AppDbContext context, MonitorStatusAlertService monitorStatusAlertService)
        {
            _context = context;
            _monitorStatusAlertService = monitorStatusAlertService;
        }

        [HttpGet]
        public async Task<IActionResult> Get()
        {
            var measurements = await _context.Measurements.Where(m=>m.MonitorPath.Monitor.UserId == User.WorkspaceId())
                .OrderByDescending(m => m.CreatedAt)
                .Take(1000)
                .Select(m => new
                {
                    id = m.Id,
                    monitorPathId = m.MonitorPathId,
                    statusCode = m.StatusCode,
                    m.Succeeded, m.ErrorReason, m.Observation,
                    dnsLookupMs = m.DnsLookupMs,
                    connectMs = m.ConnectMs,
                    tlsHandshakeMs = m.TlsHandshakeMs,
                    timeToFirstByteMs = m.TimeToFirstByteMs,
                    totalTimeMs = m.TotalTimeMs,
                    createdAt = m.CreatedAt,
                    keywordMatched = m.KeywordMatched
                })
                .ToListAsync();

            return Ok(measurements);
        }

        [HttpGet("path/{monitorPathId:long}")]
        public async Task<IActionResult> GetByPath(long monitorPathId, [FromQuery] int? hours)
        {
            var query = _context.Measurements.Where(m=>m.MonitorPath.Monitor.UserId == User.WorkspaceId())
                .Where(m => m.MonitorPathId == monitorPathId);

            if (hours.HasValue)
            {
                var fromTime = DateTime.UtcNow.AddHours(-Math.Clamp(hours.Value,1,24*366));
                query = query.Where(m => m.CreatedAt >= fromTime);
            }

            var measurements = await query
                .OrderByDescending(m => m.CreatedAt)
                .Take(5000)
                .OrderBy(m => m.CreatedAt)
                .Select(m => new
                {
                    createdAt = m.CreatedAt,
                    statusCode = m.StatusCode,
                    m.Succeeded, m.ErrorReason, m.Observation,
                    dnsLookupMs = m.DnsLookupMs,
                    connectMs = m.ConnectMs,
                    tlsHandshakeMs = m.TlsHandshakeMs,
                    timeToFirstByteMs = m.TimeToFirstByteMs,
                    totalTimeMs = m.TotalTimeMs,
                    keywordMatched = m.KeywordMatched
                })
                .ToListAsync();

            return Ok(measurements);
        }

        [HttpGet("path/{monitorPathId:long}/latest")]
        public async Task<IActionResult> GetLatestByPath(long monitorPathId)
        {
            var latestMeasurement = await _context.Measurements.Where(m=>m.MonitorPath.Monitor.UserId == User.WorkspaceId())
                .Where(m => m.MonitorPathId == monitorPathId)
                .OrderByDescending(m => m.CreatedAt)
                .Select(m => new
                {
                    monitorPathId = m.MonitorPathId,
                    statusCode = m.StatusCode,
                    m.Succeeded, m.ErrorReason, m.Observation,
                    totalTimeMs = m.TotalTimeMs,
                    createdAt = m.CreatedAt
                })
                .FirstOrDefaultAsync();

            if (latestMeasurement == null)
                return NotFound("Ingen målinger fundet for denne sti.");

            return Ok(latestMeasurement);
        }
    }
}

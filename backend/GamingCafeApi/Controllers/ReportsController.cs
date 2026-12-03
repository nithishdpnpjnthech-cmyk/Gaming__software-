using System.Text;
using GamingCafe.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class ReportsController(GamingCafeDbContext db) : ControllerBase
{
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] string range = "week", CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var days = range.ToLowerInvariant() switch
        {
            "day" => 1,
            "month" => 30,
            _ => 7
        };
        var since = now.Date.AddDays(-(days - 1));

        var confirmedRevenue = await db.SessionPayments.AsNoTracking()
            .Where(p => p.PaidAt >= since && (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED"))
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

        var totalSessions = await db.GamingSessions.AsNoTracking()
            .CountAsync(s => s.CreatedAt >= since, ct);

        var activeSessions = await db.GamingSessions.AsNoTracking()
            .CountAsync(s => s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED", ct);

        var totalDevices = await db.Devices.AsNoTracking()
            .CountAsync(d => d.RegistrationStatus == "APPROVED", ct);

        var maintenanceDevices = await db.Devices.AsNoTracking()
            .CountAsync(d => d.RegistrationStatus == "APPROVED" && d.IsMaintenance, ct);

        var totalCustomers = await db.Customers.AsNoTracking().CountAsync(ct);

        var payments = await db.SessionPayments.AsNoTracking()
            .Where(p => p.PaidAt >= since && (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED"))
            .Select(p => new { p.PaidAt, p.Amount })
            .ToListAsync(ct);

        var dailySeries = Enumerable.Range(0, days)
            .Select(offset => since.AddDays(offset))
            .Select(day => new
            {
                date = day.ToString("yyyy-MM-dd"),
                revenue = payments.Where(p => p.PaidAt.Date == day.Date).Sum(p => p.Amount)
            })
            .ToList();

        return Ok(new
        {
            range,
            sinceUtc = since,
            confirmedRevenue,
            totalSessions,
            activeSessions,
            totalDevices,
            maintenanceDevices,
            totalCustomers,
            dailySeries
        });
    }

    [HttpGet("notifications")]
    public async Task<IActionResult> GetNotifications([FromQuery] int limit = 50, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 200);
        var items = await db.NotificationOutbox.AsNoTracking()
            .OrderByDescending(n => n.CreatedAtUtc)
            .Take(limit)
            .Select(n => new
            {
                n.Id,
                n.EventType,
                n.TargetGroup,
                n.MethodName,
                n.Status,
                n.AttemptCount,
                n.LastError,
                n.CreatedAtUtc,
                n.DeliveredAtUtc
            })
            .ToListAsync(ct);

        return Ok(items);
    }

    [HttpGet("export/sessions.csv")]
    public async Task<IActionResult> ExportSessionsCsv([FromQuery] int days = 30, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.Date.AddDays(-Math.Clamp(days, 1, 365));
        var rows = await db.GamingSessions.AsNoTracking()
            .Include(s => s.Device)
            .Where(s => s.CreatedAt >= since)
            .OrderByDescending(s => s.CreatedAt)
            .Take(1000)
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("SessionId,DeviceCode,CustomerName,Status,DurationMinutes,TotalAmount,PaymentStatus,CreatedAtUtc");
        foreach (var s in rows)
        {
            var customer = (s.CustomerName ?? "").Replace("\"", "\"\"");
            sb.AppendLine($"{s.Id},{s.Device?.DeviceCode ?? ""},\"{customer}\",{s.SessionStatus},{s.AllocatedDurationMinutes},{s.TotalAmount:F2},{s.PaymentStatus},{s.CreatedAt:O}");
        }

        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"gcms-sessions-{DateTime.UtcNow:yyyyMMdd}.csv");
    }
}

using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

internal static class SessionCompletionLockContext
{
    // Read the session, device watermark and occupancy from one database snapshot.
    internal static Task<long> ReadCurrentSessionRevisionAsync(
        GamingCafeDbContext db, DeviceCommand command, CancellationToken ct) =>
        db.Database.SqlQuery<long>($"""
            SELECT s.session_revision AS "Value"
            FROM gaming_sessions s
            JOIN device_session_revisions r ON r.device_id = s.device_id
            WHERE s.id = {command.CompletionSessionId}
              AND s.device_id = {command.DeviceId}
              AND r.revision = {command.CompletionDeviceRevision}
              AND s.session_status IN ('COMPLETED', 'CANCELLED', 'TERMINATED')
              AND NOT EXISTS (
                SELECT 1 FROM gaming_sessions current_session
                WHERE current_session.device_id = s.device_id
                  AND current_session.session_status IN ('CREATED', 'ACTIVE', 'PAUSED')
              )
            """).SingleOrDefaultAsync(ct);
}

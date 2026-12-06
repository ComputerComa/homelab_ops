using System.Text.Json;
using System.Text.RegularExpressions;
using HomelabOps.Data;
using HomelabOps.Incidents;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed partial class ApprovalQueue(IDbContextFactory<ApplicationDbContext> contexts, SshRoutes routes, ApprovalCallbacks callbacks)
{
    public async Task<ApprovalRequest> SubmitAsync(Guid requestId, Guid incidentId, string agent, string target,
        string action, string[]? arguments, string reason, CancellationToken ct, bool external = false)
    {
        if (requestId == Guid.Empty || incidentId == Guid.Empty)
            throw new JournalException("Request and incident IDs must be nonempty UUIDs.");

        if (target is null || action is null || !Identifier().IsMatch(target) || !Identifier().IsMatch(action))
            throw new JournalException("Use lowercase target and action names with letters, numbers, or hyphens.");

        arguments ??= [];
        if (arguments.Length > 16 || arguments.Any(argument =>
            argument is null || argument.Length > 256 || argument.Any(char.IsControl)))
            throw new JournalException("Supply up to 16 arguments of at most 256 characters each, without control characters.");

        reason = reason?.Trim() ?? "";
        if (reason.Length is < 1 or > 2000)
            throw new JournalException("A reason between 1 and 2,000 characters is required.");

        var route = external ? null : routes.Find(target, action);
        var automatic = route?.Automatic is true;
        var now = DateTime.UtcNow;
        var request = new ApprovalRequest
        {
            Id = requestId,
            IncidentId = incidentId,
            Agent = agent,
            Target = target,
            Action = action,
            ArgumentsJson = JsonSerializer.Serialize(arguments),
            Reason = reason,
            RouteFingerprint = route?.Fingerprint,
            External = external,
            RequestedUtc = now,
            ExpiresUtc = external ? now.AddHours(24) : now.AddMinutes(15),
            State = automatic ? ApprovalState.Approved : ApprovalState.Pending,
            DecidedBy = automatic ? "Automatic SSH policy" : null,
            DecidedUtc = automatic ? now : null
        };

        await using var db = await contexts.CreateDbContextAsync(ct);
        db.ApprovalRequests.Add(request);
        try
        {
            await db.SaveChangesAsync(ct);
            return request;
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 787 })
        {
            throw new JournalException("Incident not found.");
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
        {
            var existing = await db.ApprovalRequests.AsNoTracking().SingleAsync(item => item.Id == requestId, ct);
            if (existing.IncidentId != incidentId || existing.Agent != agent || existing.Target != target ||
                existing.Action != action || existing.ArgumentsJson != request.ArgumentsJson ||
                existing.Reason != reason || existing.External != external)
                throw new JournalException("This request ID is already in use.");

            return existing;
        }
    }

    public async Task<MobileDecision> DecideFromDeviceAsync(Guid id, string secret, bool approve, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var devices = ApprovalDevices.Paired(db, ApprovalDevices.Hash(secret));
        var device = await devices.Select(item => new { item.Id, item.OperatorName, item.Label }).SingleOrDefaultAsync(ct);
        if (device is null)
            return MobileDecision.Unauthorized;

        var request = await db.ApprovalRequests.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);
        if (request is null || (approve && !ApprovalPushWorker.CanApproveFromNotification(request)))
            return MobileDecision.Closed;

        var now = DateTime.UtcNow;
        var state = approve ? ApprovalState.Approved : ApprovalState.Denied;
        var actor = $"{device.OperatorName} ({device.Label})";
        var updated = await db.ApprovalRequests.Where(item => item.Id == id &&
                item.State == ApprovalState.Pending && item.ExpiresUtc > now && devices.Any())
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, state)
                .SetProperty(item => item.DecidedBy, actor)
                .SetProperty(item => item.DecidedUtc, now), ct);
        if (updated == 1) callbacks.Wake();
        return updated == 1 ? MobileDecision.Accepted : MobileDecision.Closed;
    }

    public async Task<ApprovalRequest?> FindAsync(Guid id, string? agent = null, CancellationToken ct = default)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ApprovalRequests.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id && (agent == null || item.Agent == agent), ct);
    }

    public async Task<List<ApprovalRequest>> ListAsync(Guid? incidentId = null)
    {
        await using var db = await contexts.CreateDbContextAsync();
        var query = db.ApprovalRequests.AsNoTracking();
        if (incidentId is { } id)
            return await query.Where(item => item.IncidentId == id).OrderByDescending(item => item.RequestedUtc).ToListAsync();

        return await query.OrderByDescending(item => item.State == ApprovalState.Pending && item.ExpiresUtc > DateTime.UtcNow)
            .ThenByDescending(item => item.RequestedUtc).ToListAsync();
    }

    public async Task<bool> DecideAsync(Guid id, string operatorName, bool approve, bool fromTelegram = false)
    {
        await using var db = await contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var state = approve ? ApprovalState.Approved : ApprovalState.Denied;
        var updated = await db.ApprovalRequests.Where(item => item.Id == id &&
                item.State == ApprovalState.Pending && item.ExpiresUtc > now &&
                (!fromTelegram || (item.TelegramNotifiedUtc != null &&
                    (!approve || (item.ArgumentsJson.Length <= 350 && item.Reason.Length <= 350)))))
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, state)
                .SetProperty(item => item.DecidedBy, operatorName)
                .SetProperty(item => item.DecidedUtc, now));
        if (updated == 1) callbacks.Wake();
        return updated == 1;
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,63}\z")]
    private static partial Regex Identifier();
}

public enum MobileDecision { Accepted, Unauthorized, Closed }

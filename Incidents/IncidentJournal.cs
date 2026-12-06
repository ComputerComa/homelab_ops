using HomelabOps.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Incidents;

public sealed class IncidentJournal(IDbContextFactory<ApplicationDbContext> contexts)
{
    public async Task<IReadOnlyList<IncidentListItem>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Incidents.AsNoTracking().OrderByDescending(incident => incident.OpenedUtc)
            .ThenBy(incident => incident.Id)
            .Select(incident => new IncidentListItem(incident.Id, incident.Title, incident.Actor,
                incident.OpenedUtc, incident.Entries.Any(entry => entry.Section == IncidentSection.Resolution)))
            .ToListAsync(ct);
    }

    public async Task<List<IncidentListItem>> ListOpenAsync(int offset, int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Incidents.AsNoTracking()
            .Where(incident => !incident.Entries.Any(entry => entry.Section == IncidentSection.Resolution))
            .OrderByDescending(incident => incident.OpenedUtc)
            .ThenBy(incident => incident.Id)
            .Skip(offset).Take(count)
            .Select(incident => new IncidentListItem(incident.Id, incident.Title, incident.Actor, incident.OpenedUtc, false))
            .ToListAsync(ct);
    }

    public async Task<(Incident Incident, bool Resolved, List<IncidentEntry> Entries)?> ReadAsync(
        Guid id, long afterEntryId, int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var header = await db.Incidents.AsNoTracking().Where(incident => incident.Id == id)
            .Select(incident => new
            {
                Incident = incident,
                Resolved = incident.Entries.Any(entry => entry.Section == IncidentSection.Resolution)
            })
            .SingleOrDefaultAsync(ct);
        if (header is null)
            return null;

        var entries = await db.IncidentEntries.AsNoTracking()
            .Where(entry => entry.IncidentId == id && entry.Id > afterEntryId)
            .OrderBy(entry => entry.Id).Take(count).ToListAsync(ct);
        return (header.Incident, header.Resolved, entries);
    }

    public async Task<Incident?> FindAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Incidents.AsNoTracking().Include(incident => incident.Entries.OrderBy(entry => entry.Id))
            .SingleOrDefaultAsync(incident => incident.Id == id, ct);
    }

    public async Task<Guid> OpenAsync(Guid id, string title, string summary, string actor, CancellationToken ct)
    {
        ValidateId(id, "incidentId");
        var incident = new Incident
        {
            Id = id,
            Title = RequiredText(title, "title", 160),
            Summary = RequiredText(summary, "summary"),
            Actor = actor,
            OpenedUtc = DateTime.UtcNow
        };
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.Incidents.Add(incident);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            var existing = await db.Incidents.AsNoTracking().SingleAsync(item => item.Id == id, ct);
            if (existing.Title != incident.Title || existing.Summary != incident.Summary || existing.Actor != actor)
                throw new JournalException("This incident ID is already in use.");
        }

        return id;
    }

    public async Task<long> AppendAsync(Guid id, Guid operationId, IncidentSection section, string action,
        string result, string actor, CancellationToken ct)
    {
        ValidateId(id, "incidentId");
        ValidateId(operationId, "operationId");
        var entry = new IncidentEntry
        {
            IncidentId = id,
            OperationId = operationId,
            Section = section,
            Action = RequiredText(action, "action"),
            Result = RequiredText(result, "result"),
            Actor = actor,
            RecordedUtc = DateTime.UtcNow
        };
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.IncidentEntries.Add(entry);

        try
        {
            await db.SaveChangesAsync(ct);
            return entry.Id;
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 787 })
        {
            throw new JournalException("Incident not found.");
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            var existing = await db.IncidentEntries.AsNoTracking()
                .SingleOrDefaultAsync(item => item.IncidentId == id && item.OperationId == operationId, ct);
            if (existing is null)
                throw new JournalException("This incident already has a resolution.");

            if (existing.Section != section || existing.Action != entry.Action ||
                existing.Result != entry.Result || existing.Actor != actor)
                throw new JournalException("This operation ID was already used for a different entry.");

            return existing.Id;
        }
    }

    private static bool IsUniqueViolation(DbUpdateException error) =>
        error.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 or 2067 };

    private static void ValidateId(Guid id, string name)
    {
        if (id == Guid.Empty)
            throw new JournalException($"{name} must be a nonempty UUID.");
    }

    private static string RequiredText(string? value, string name, int maxLength = 8000)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength)
            throw new JournalException($"{name} is required and must be at most {maxLength} characters.");
        return value.Trim();
    }
}

public sealed class JournalException(string message) : Exception(message);

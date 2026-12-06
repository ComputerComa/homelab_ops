using System.ComponentModel;
using System.Security.Claims;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HomelabOps.Incidents;

[McpServerToolType]
public sealed class IncidentTools(IncidentJournal journal, IHttpContextAccessor context, IncidentActorNames actorNames)
{
    [McpServerTool(Name = "list_open_incidents", ReadOnly = true, OpenWorld = false)]
    [Description("List open incidents, newest first. Use nextOffset to fetch the next page.")]
    public async Task<object> ListOpen(CancellationToken cancellationToken,
        [Description("Number of incidents to skip.")] int offset = 0,
        [Description("Page size from 1 to 50.")] int limit = 20)
    {
        ValidatePage(limit, offset);
        var page = await journal.ListOpenAsync(offset, limit + 1, cancellationToken);
        return new
        {
            incidents = page.Take(limit).Select(incident => new
            {
                incidentId = incident.Id,
                incident.Title,
                openedBy = actorNames.Display(incident.Actor),
                openedUtc = AsUtc(incident.OpenedUtc)
            }).ToArray(),
            nextOffset = page.Count > limit ? (long?)offset + limit : null
        };
    }

    [McpServerTool(Name = "get_incident", ReadOnly = true, OpenWorld = false)]
    [Description("Read an open or resolved incident and its journal entries in order. Entries include investigation, remediation, verification, operator notes, and resolution. Use nextAfterEntryId to fetch the next page.")]
    public async Task<object> Get(Guid incidentId, CancellationToken cancellationToken,
        [Description("Return entries after this ID. Use 0 to start at the beginning.")] long afterEntryId = 0,
        [Description("Page size from 1 to 50.")] int limit = 20)
    {
        if (incidentId == Guid.Empty)
            throw new McpException("incidentId must be a nonempty UUID.");

        ValidatePage(limit, afterEntryId);
        var page = await journal.ReadAsync(incidentId, afterEntryId, limit + 1, cancellationToken)
            ?? throw new McpException("Incident not found.");
        return new
        {
            incidentId = page.Incident.Id,
            page.Incident.Title,
            page.Incident.Summary,
            status = page.Resolved ? "Resolved" : "Open",
            openedBy = actorNames.Display(page.Incident.Actor),
            openedUtc = AsUtc(page.Incident.OpenedUtc),
            entries = page.Entries.Take(limit).Select(entry => new
            {
                entryId = entry.Id,
                entry.OperationId,
                section = entry.Section.ToString(),
                entry.Action,
                entry.Result,
                actor = actorNames.Display(entry.Actor),
                recordedUtc = AsUtc(entry.RecordedUtc)
            }).ToArray(),
            nextAfterEntryId = page.Entries.Count > limit ? (long?)page.Entries[limit - 1].Id : null
        };
    }

    private static void ValidatePage(int limit, long position)
    {
        if (limit is < 1 or > 50)
            throw new McpException("limit must be between 1 and 50.");
        if (position < 0)
            throw new McpException("The page position must be nonnegative.");
    }

    private static DateTime AsUtc(DateTime timestamp) => DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);

    [McpServerTool(Name = "open_incident", OpenWorld = false, Destructive = false, Idempotent = true)]
    [Description("Open an incident in the append-only homelab journal. Generate one UUID for this incident and reuse it if retrying.")]
    public async Task<object> Open(Guid incidentId, string title, string summary, CancellationToken cancellationToken)
    {
        try
        {
            return new { incidentId = await journal.OpenAsync(incidentId, title, summary, Actor, cancellationToken) };
        }
        catch (JournalException error)
        {
            throw new McpException(error.Message);
        }
    }

    [McpServerTool(Name = "append_incident_step", OpenWorld = false, Destructive = false, Idempotent = true)]
    [Description("Append a step with the action taken and the observed result. Generate one operation UUID per step and reuse it if retrying.")]
    public Task<object> Append(Guid incidentId, Guid operationId,
        [Description("Investigation, Remediation, or Verification.")] string section,
        string action, string result, CancellationToken cancellationToken)
    {
        var parsed = section?.Trim().ToLowerInvariant() switch
        {
            "investigation" => IncidentSection.Investigation,
            "remediation" => IncidentSection.Remediation,
            "verification" => IncidentSection.Verification,
            _ => throw new McpException("Section must be Investigation, Remediation, or Verification.")
        };

        return RecordAsync(incidentId, operationId, parsed, action, result, cancellationToken);
    }

    [McpServerTool(Name = "resolve_incident", OpenWorld = false, Destructive = false, Idempotent = true)]
    [Description("Mark the incident resolved by appending its resolution summary. Reuse the operation UUID if retrying.")]
    public Task<object> Resolve(Guid incidentId, Guid operationId, string summary, CancellationToken cancellationToken) =>
        RecordAsync(incidentId, operationId, IncidentSection.Resolution, "Incident resolved", summary, cancellationToken);

    private string Actor => context.HttpContext?.User.FindFirstValue(ClaimTypes.Name)
        ?? throw new McpException("An authenticated agent is required.");

    private async Task<object> RecordAsync(Guid incidentId, Guid operationId, IncidentSection section, string action,
        string result, CancellationToken cancellationToken)
    {
        try
        {
            return new { incidentId, entryId = await journal.AppendAsync(incidentId, operationId, section,
                action, result, Actor, cancellationToken) };
        }
        catch (JournalException error)
        {
            throw new McpException(error.Message);
        }
    }
}

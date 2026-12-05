using System.ComponentModel;
using System.Security.Claims;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HomelabOps.Incidents;

[McpServerToolType]
public sealed class IncidentTools(IncidentJournal journal, IHttpContextAccessor context)
{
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

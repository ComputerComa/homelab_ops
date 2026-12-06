namespace HomelabOps.Incidents;

public enum IncidentSection
{
    Investigation,
    Remediation,
    Verification,
    Resolution,
    Note
}

public sealed class Incident
{
    public Guid Id { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required string Actor { get; init; }
    public DateTime OpenedUtc { get; init; }
    public List<IncidentEntry> Entries { get; } = [];
}

public sealed class IncidentEntry
{
    public long Id { get; init; }
    public Guid IncidentId { get; init; }
    public Guid OperationId { get; init; }
    public IncidentSection Section { get; init; }
    public required string Action { get; init; }
    public required string Result { get; init; }
    public required string Actor { get; init; }
    public DateTime RecordedUtc { get; init; }
}

public sealed record IncidentListItem(Guid Id, string Title, string Actor, DateTime OpenedUtc, bool Resolved);

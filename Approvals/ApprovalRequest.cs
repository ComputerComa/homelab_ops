namespace HomelabOps.Approvals;

public enum ApprovalState
{
    Pending,
    Approved,
    Denied,
    Running,
    Succeeded,
    Failed,
    Unknown,
    Expired
}

public sealed class ApprovalRequest
{
    public Guid Id { get; init; }
    public Guid IncidentId { get; init; }
    public required string Agent { get; init; }
    public required string Target { get; init; }
    public required string Action { get; init; }
    public required string ArgumentsJson { get; init; }
    public required string Reason { get; init; }
    public string? RouteFingerprint { get; init; }
    public bool External { get; init; }
    public DateTime RequestedUtc { get; init; }
    public DateTime ExpiresUtc { get; init; }
    public ApprovalState State { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public string? Outcome { get; set; }
    public DateTime? TelegramNotifiedUtc { get; set; }

    public ApprovalState StatusAt(DateTime now) =>
        ExpiresUtc <= now && (State == ApprovalState.Pending || (!External && State == ApprovalState.Approved))
            ? ApprovalState.Expired : State;
}

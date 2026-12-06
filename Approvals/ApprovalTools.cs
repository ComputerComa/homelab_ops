using System.ComponentModel;
using System.Security.Claims;
using HomelabOps.Incidents;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HomelabOps.Approvals;

[McpServerToolType]
public sealed class ApprovalTools(ApprovalQueue queue, IHttpContextAccessor context, ApprovalCallbacks callbacks)
{
    [McpServerTool(Name = "request_ssh_action", OpenWorld = true, Idempotent = true)]
    [Description("Request a named SSH action through Homelab Ops linked to an incident. Configured automatic actions can execute without human review. Other requests wait for an operator. Reuse the request UUID when retrying.")]
    public async Task<object> Request(Guid requestId, Guid incidentId, string target, string action,
        string[] arguments, string reason, CancellationToken cancellationToken)
    {
        try
        {
            return Status(await queue.SubmitAsync(requestId, incidentId, Actor, target, action, arguments, reason,
                cancellationToken));
        }
        catch (JournalException error)
        {
            throw new McpException(error.Message);
        }
    }

    [McpServerTool(Name = "get_ssh_action_status", ReadOnly = true, OpenWorld = false)]
    [Description("Read the decision and result of an SSH action requested by the current agent.")]
    public async Task<object> GetStatus(Guid requestId, CancellationToken cancellationToken) =>
        Status(await queue.FindAsync(requestId, Actor, cancellationToken) is { External: false } request
            ? request : throw new McpException("SSH action request not found."));

    [McpServerTool(Name = "register_webhook", OpenWorld = true, Idempotent = true)]
    [Description("Register one signed webhook for a single SSH request owned by the caller. Retries expire at the supplied UTC timestamp.")]
    public async Task<object> RegisterWebhook(Guid registrationId, Guid requestId, string url, string secret, DateTimeOffset expiresUtc, CancellationToken cancellationToken)
    {
        try
        {
            return await callbacks.RegisterAsync(Actor, registrationId, requestId, url, secret, expiresUtc, cancellationToken);
        }
        catch (JournalException error)
        {
            throw new McpException(error.Message);
        }
    }

    private string Actor => context.HttpContext?.User.FindFirstValue(ClaimTypes.Name)
        ?? throw new McpException("An authenticated agent is required.");

    private static object Status(ApprovalRequest request) => new
    {
        requestId = request.Id,
        request.IncidentId,
        status = request.StatusAt(DateTime.UtcNow).ToString(),
        expiresUtc = AsUtc(request.ExpiresUtc),
        executionConfigured = request.RouteFingerprint is not null,
        decidedUtc = AsUtc(request.DecidedUtc),
        finishedUtc = AsUtc(request.FinishedUtc),
        request.Outcome
    };

    private static DateTime? AsUtc(DateTime? value) =>
        value is { } timestamp ? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc) : null;
}

using System.Net.Http.Headers;
using System.Security.Claims;
using HomelabOps.Incidents;

namespace HomelabOps.Approvals;

public static class MobileApprovalEndpoints
{
    public static void MapMobileApprovals(this WebApplication app)
    {
        var mobile = app.MapGroup("/api/mobile");
        mobile.MapPost("/pair", async (Pairing input, ApprovalDevices devices, CancellationToken ct) =>
        {
            if (!IsSecret(input.Code) || !IsPushToken(input.PushToken))
                return Results.BadRequest();
            var pair = await devices.PairAsync(input.Code!, input.PushToken!, ct);
            return pair is { } result
                ? Results.Ok(new { result.DeviceId, deviceToken = result.Secret })
                : Results.Unauthorized();
        });

        mobile.MapPut("/push-token", async (PushRegistration input, HttpRequest request, ApprovalDevices devices,
            CancellationToken ct) =>
        {
            if (Bearer(request) is not { } secret)
                return Results.Unauthorized();
            if (!IsPushToken(input.PushToken))
                return Results.BadRequest();
            return await devices.UpdateTokenAsync(secret, input.PushToken!, ct)
                ? Results.NoContent() : Results.Unauthorized();
        });

        mobile.MapPost("/approvals/{id:guid}/decision", async (Guid id, Decision input, HttpRequest request,
            ApprovalQueue queue, CancellationToken ct) =>
        {
            if (Bearer(request) is not { } secret)
                return Results.Unauthorized();
            if (input.Approve is not { } approve)
                return Results.BadRequest();
            return await queue.DecideFromDeviceAsync(id, secret, approve, ct) switch
            {
                MobileDecision.Accepted => Results.NoContent(),
                MobileDecision.Unauthorized => Results.Unauthorized(),
                _ => Results.Conflict(new { error = "The request is no longer pending." })
            };
        });

        var external = app.MapGroup("/api/external-approvals").RequireAuthorization("IncidentAgent");
        external.MapPost("/", async (ExternalRequest input, ClaimsPrincipal user, ApprovalQueue queue, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(Status(await queue.SubmitAsync(input.RequestId, input.IncidentId, user.Identity!.Name!,
                    input.Target, input.Action, input.Arguments, input.Reason, ct, external: true)));
            }
            catch (JournalException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });
        external.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, ApprovalQueue queue, CancellationToken ct) =>
            await queue.FindAsync(id, user.Identity!.Name!, ct) is { External: true } request
                ? Results.Ok(Status(request)) : Results.NotFound());
    }

    private static object Status(ApprovalRequest request) => new
    {
        requestId = request.Id,
        status = request.StatusAt(DateTime.UtcNow).ToString(),
        expiresUtc = DateTime.SpecifyKind(request.ExpiresUtc, DateTimeKind.Utc)
    };

    private static string? Bearer(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header) &&
        header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) && IsSecret(header.Parameter)
            ? header.Parameter : null;

    private static bool IsSecret(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool IsPushToken(string? value) => value is { Length: > 0 and <= 4096 } && !value.Any(char.IsWhiteSpace);

    private sealed record Pairing(string? Code, string? PushToken);
    private sealed record PushRegistration(string? PushToken);
    private sealed record Decision(bool? Approve);
    private sealed record ExternalRequest(Guid RequestId, Guid IncidentId, string Target, string Action,
        string[]? Arguments, string Reason);
}

using System.Net.Http.Headers;
using Google.Apis.Auth.OAuth2;
using HomelabOps.Data;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed class ApprovalPushWorker(IDbContextFactory<ApplicationDbContext> contexts, IHttpClientFactory clients,
    IConfiguration config, ILogger<ApprovalPushWorker> logger) : BackgroundService
{
    private static readonly string[] Scopes = ["https://www.googleapis.com/auth/firebase.messaging"];

    internal static bool CanApproveFromNotification(ApprovalRequest request) =>
        request.ArgumentsJson.Length <= 350 && request.Reason.Length <= 350;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var project = config["MobilePush:FirebaseProjectId"];
        if (string.IsNullOrWhiteSpace(project))
            return;

        GoogleCredential? credential = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                credential ??= (await GoogleCredential.GetApplicationDefaultAsync(ct)).CreateScoped(Scopes);
                await SendPendingAsync(project, credential, ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Mobile push could not run ({ErrorType}). Check Firebase configuration.",
                    error.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
    }

    private async Task SendPendingAsync(string project, GoogleCredential credential, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        var pending = await (
            from request in db.ApprovalRequests.AsNoTracking()
            where request.State == ApprovalState.Pending && request.ExpiresUtc > now
            from device in db.ApprovalDevices.AsNoTracking()
            where device.PushToken != null && device.RevokedUtc == null
            where !db.ApprovalDeliveries.Any(delivery => delivery.DeviceId == device.Id && delivery.RequestId == request.Id)
            orderby request.RequestedUtc
            select new { Request = request, device.Id, device.PushToken }).Take(25).ToListAsync(ct);
        if (pending.Count == 0)
            return;

        using var client = clients.CreateClient("ApprovalPush");
        var accessToken = await credential.UnderlyingCredential.GetAccessTokenForRequestAsync(cancellationToken: ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        foreach (var item in pending)
        {
            var request = item.Request;
            var expires = DateTime.SpecifyKind(request.ExpiresUtc, DateTimeKind.Utc);
            var ttl = (int)(expires - DateTime.UtcNow).TotalSeconds;
            if (ttl <= 0)
                continue;

            var showDetails = CanApproveFromNotification(request);
            var body = showDetails
                ? $"Requested by {request.Agent}\n{request.Reason}\nArguments: {request.ArgumentsJson}"
                : "Open LabOps to review the full request.";
            using var response = await client.PostAsJsonAsync(
                $"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(project)}/messages:send",
                new
                {
                    message = new
                    {
                        token = item.PushToken,
                        android = new { priority = "HIGH", ttl = $"{ttl}s" },
                        data = new
                        {
                            requestId = request.Id.ToString(),
                            deviceId = item.Id.ToString(),
                            title = $"{request.Action} · {request.Target}",
                            body,
                            approveInTray = showDetails ? "true" : "false",
                            expiresUtc = expires.ToString("O")
                        }
                    }
                }, ct);
            var tokenUnregistered = response.StatusCode == System.Net.HttpStatusCode.NotFound &&
                (await response.Content.ReadAsStringAsync(ct)).Contains("\"UNREGISTERED\"", StringComparison.Ordinal);
            if (!response.IsSuccessStatusCode && !tokenUnregistered)
            {
                logger.LogWarning("Firebase returned HTTP {Status} for approval {RequestId}.",
                    (int)response.StatusCode, request.Id);
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
                    await Task.Delay(delay, ct);
                    return;
                }
                continue;
            }

            db.ApprovalDeliveries.Add(new ApprovalDelivery { DeviceId = item.Id, RequestId = request.Id });
            await db.SaveChangesAsync(ct);
        }
    }
}

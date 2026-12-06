using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HomelabOps.Data;
using HomelabOps.Incidents;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed class ApprovalCallback
{
    public Guid Id { get; init; }
    public Guid RequestId { get; init; }
    public required string Agent { get; init; }
    public required string Url { get; init; }
    public required string SecretHash { get; init; }
    public string? EncryptedSecret { get; set; }
    public DateTime ExpiresUtc { get; init; }
    public DateTime? RetryUtc { get; set; }
    public int Attempts { get; set; }
    public string Status { get; set; } = "waiting";
}

public sealed class ApprovalCallbacks(IDbContextFactory<ApplicationDbContext> contexts, IConfiguration configuration,
    IDataProtectionProvider protection)
{
    private readonly IDataProtector secrets = (configuration["ApprovalWebhook:KeyDirectory"] is { Length: > 0 } directory
        ? DataProtectionProvider.Create(new DirectoryInfo(directory), options => options.SetApplicationName("HomelabOps.ApprovalCallback"))
        : protection).CreateProtector("HomelabOps.ApprovalCallback.v1");
    private readonly SemaphoreSlim wake = new(0, 1);

    public async Task<object> RegisterAsync(string agent, Guid registrationId, Guid requestId, string url,
        string secret, DateTimeOffset expiresUtc, CancellationToken ct)
    {
        if (!agent.Equals("Hermes", StringComparison.OrdinalIgnoreCase) &&
            agent != configuration["IncidentActors:HermesOAuthActor"])
            throw new JournalException("Only the configured Hermes identity can register an approval webhook.");
        if (registrationId == Guid.Empty || requestId == Guid.Empty ||
            secret is null || Encoding.UTF8.GetByteCount(secret) is < 1 or > 1024)
            throw new JournalException("Provide nonempty UUIDs and a signing secret between 1 and 1024 UTF-8 bytes.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.AbsoluteUri != ConfiguredUrl)
            throw new JournalException("This URL is not configured as the Hermes approval callback.");

        await using var db = await contexts.CreateDbContextAsync(ct);
        var expiry = expiresUtc.UtcDateTime;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        var existing = await db.ApprovalCallbacks.AsNoTracking().SingleOrDefaultAsync(item => item.Id == registrationId, ct);
        if (existing is null)
        {
            var request = await db.ApprovalRequests.AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == requestId && item.Agent == agent && !item.External, ct)
                ?? throw new JournalException("SSH action request not found.");
            var now = DateTime.UtcNow;
            if (expiry <= now || expiry > now.AddHours(1) || expiry > request.ExpiresUtc.AddMinutes(15))
                throw new JournalException("Expiry must be in the future, within one hour, and within 15 minutes of request expiry.");

            var encrypted = secrets.Protect(secret);
            var protectedHash = secrets.Protect(hash);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ApprovalCallbacks (Id, RequestId, Agent, Url, SecretHash, EncryptedSecret, ExpiresUtc, Attempts, Status)
                VALUES ({registrationId}, {requestId}, {agent}, {uri.AbsoluteUri}, {protectedHash}, {encrypted}, {expiry}, 0, 'waiting')
                ON CONFLICT DO NOTHING
                """, ct);
            existing = await db.ApprovalCallbacks.AsNoTracking().SingleOrDefaultAsync(item => item.Id == registrationId, ct)
                ?? throw new JournalException("This request already has a webhook registration.");
        }

        if (existing.Agent != agent || existing.RequestId != requestId || existing.Url != uri.AbsoluteUri ||
            existing.ExpiresUtc != expiry || !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(secrets.Unprotect(existing.SecretHash)), Convert.FromHexString(hash)))
            throw new JournalException("This registration ID is already in use.");

        Wake();
        var status = existing.EncryptedSecret is not null && existing.ExpiresUtc <= DateTime.UtcNow
            ? "expired" : existing.Status;
        return new { registrationId, requestId, expiresUtc, status };
    }

    internal string Decrypt(string ciphertext) => secrets.Unprotect(ciphertext);

    internal string? ConfiguredUrl => Uri.TryCreate(configuration["ApprovalWebhook:HermesUrl"], UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
        ? uri.AbsoluteUri : null;

    internal void Wake()
    {
        try { wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    internal Task WaitAsync(CancellationToken ct) => wake.WaitAsync(TimeSpan.FromSeconds(2), ct);
}

public sealed class ApprovalCallbackWorker(IDbContextFactory<ApplicationDbContext> contexts, ApprovalCallbacks callbacks,
    IHttpClientFactory clients, ILogger<ApprovalCallbackWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await DispatchAsync(ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Approval callback worker encountered {ErrorType}.", error.GetType().Name);
            }
            await callbacks.WaitAsync(ct);
        }
    }

    private async Task DispatchAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        await db.ApprovalCallbacks.Where(item => item.EncryptedSecret != null && item.ExpiresUtc <= now)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.EncryptedSecret, (string?)null)
                .SetProperty(item => item.Status, "expired"), ct);
        if (callbacks.ConfiguredUrl is not { } configuredUrl)
            return;

        var pending = await (from registration in db.ApprovalCallbacks
            join request in db.ApprovalRequests on registration.RequestId equals request.Id
            where registration.Url == configuredUrl && registration.EncryptedSecret != null &&
                registration.ExpiresUtc > now && (registration.RetryUtc == null || registration.RetryUtc <= now) &&
                (request.DecidedUtc != null || (request.State == ApprovalState.Pending && request.ExpiresUtc <= now))
            orderby registration.ExpiresUtc, registration.Id
            select new { Registration = registration, Request = request }).Take(20).ToListAsync(ct);

        using var client = clients.CreateClient("ApprovalCallback");
        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            (delivery, token) => DeliverAsync(client, delivery.Registration, delivery.Request, token));
        await db.SaveChangesAsync(ct);
        if (pending.Count == 20)
            callbacks.Wake();
    }

    private async ValueTask DeliverAsync(HttpClient client, ApprovalCallback registration, ApprovalRequest request,
        CancellationToken ct)
    {
        var remaining = registration.ExpiresUtc - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
            return;

        var decision = request.DecidedUtc is null ? "expired" :
            request.State == ApprovalState.Denied ? "denied" : "approved";
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            event_type = "ssh_action.decided",
            schema = "homelab-ops/webhook/v1",
            requestId = request.Id,
            incidentId = request.IncidentId,
            decision,
            decidedUtc = DateTime.SpecifyKind(request.DecidedUtc ?? request.ExpiresUtc, DateTimeKind.Utc),
            finishedUtc = (DateTime?)null,
            target = request.Target,
            action = request.Action,
            arguments = JsonSerializer.Deserialize<string[]>(request.ArgumentsJson),
            outcome = (object?)null
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signed = Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray();
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(callbacks.Decrypt(registration.EncryptedSecret!)), signed);

        using var message = new HttpRequestMessage(HttpMethod.Post, registration.Url);
        message.Headers.Add("X-Webhook-Timestamp", timestamp);
        message.Headers.Add("X-Webhook-Signature-V2", Convert.ToHexStringLower(digest));
        message.Content = new ByteArrayContent(body);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var send = CancellationTokenSource.CreateLinkedTokenSource(ct);
        send.CancelAfter(remaining < TimeSpan.FromSeconds(8) ? remaining : TimeSpan.FromSeconds(8));
        try
        {
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, send.Token);
            if (response.IsSuccessStatusCode)
            {
                registration.Status = response.StatusCode == HttpStatusCode.OK &&
                    await IsIgnoredAsync(response, send.Token) ? "ignored" : "delivered";
                registration.EncryptedSecret = null;
                if (registration.Status == "ignored")
                    logger.LogError("Hermes ignored the approval event for request {RequestId}.", request.Id);
                return;
            }
            logger.LogWarning("Approval callback for {RequestId} returned HTTP {Status}.", request.Id, (int)response.StatusCode);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning("Approval callback for {RequestId} failed ({ErrorType}).", request.Id, error.GetType().Name);
        }

        registration.Attempts++;
        registration.RetryUtc = DateTime.UtcNow.AddSeconds(Math.Min(300, 5 * (1 << Math.Min(registration.Attempts - 1, 7))));
        registration.Status = "retrying";
    }

    private static async Task<bool> IsIgnoredAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(4096, ct);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
                status.GetString() == "ignored";
        }
        catch (Exception error) when (error is JsonException or HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }
}

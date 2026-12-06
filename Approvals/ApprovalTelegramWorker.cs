using System.Text.Json;
using HomelabOps.Data;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed class ApprovalTelegramWorker(IDbContextFactory<ApplicationDbContext> contexts, IHttpClientFactory clients,
    ApprovalTelegramSettings settings, ApprovalQueue queue, ILogger<ApprovalTelegramWorker> logger) : BackgroundService
{
    private ApprovalTelegramSettings.Destination? currentDestination;
    private long? nextOffset;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                if (settings.PublicOrigin is { } origin && await settings.ReadAsync(ct) is { } destination)
                {
                    await SendPendingAsync(destination, origin, ct);
                    if (destination.ChatId > 0)
                        await ReadDecisionsAsync(destination, origin, ct);
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Telegram approval notifications failed ({ErrorType}).", error.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
    }

    private async Task SendPendingAsync(ApprovalTelegramSettings.Destination destination, Uri origin, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        var pending = await db.ApprovalRequests.Where(item => item.State == ApprovalState.Pending &&
                item.ExpiresUtc > now && item.TelegramNotifiedUtc == null)
            .OrderBy(item => item.RequestedUtc).Take(10).ToListAsync(ct);

        using var client = clients.CreateClient("ApprovalTelegram");
        foreach (var request in pending)
        {
            if (request.ExpiresUtc <= DateTime.UtcNow)
                continue;

            var link = new Uri(origin, $"/approvals/{request.Id}");
            var shortDetails = destination.ChatId > 0 && ApprovalPushWorker.CanApproveFromNotification(request);
            var message = $"LabOps approval requested: {request.Action} on {request.Target}";
            if (shortDetails)
                message += $"\n{request.Reason}\nArguments: {request.ArgumentsJson}";
            using var response = await ApprovalTelegramSettings.SendAsync(client, destination, message, link, ct,
                request.Id, shortDetails);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Telegram returned HTTP {Status} for approval {RequestId}.",
                    (int)response.StatusCode, request.Id);
                await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30), ct);
                return;
            }

            request.TelegramNotifiedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task ReadDecisionsAsync(ApprovalTelegramSettings.Destination destination, Uri origin, CancellationToken ct)
    {
        if (currentDestination != destination)
        {
            currentDestination = destination;
            nextOffset = null;
        }

        using var client = clients.CreateClient("ApprovalTelegram");
        using var response = await ApprovalTelegramSettings.CallAsync(client, destination, "getUpdates",
            new { offset = nextOffset, allowed_updates = new[] { "callback_query" }, limit = 50 }, ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Telegram approval button polling returned HTTP {Status}.", (int)response.StatusCode);
            await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30), ct);
            return;
        }

        using var updates = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        foreach (var update in updates.RootElement.GetProperty("result").EnumerateArray())
        {
            if (update.TryGetProperty("callback_query", out var callback))
                await HandleDecisionAsync(client, destination, origin, callback, ct);
            nextOffset = update.GetProperty("update_id").GetInt64() + 1;
        }
    }

    private async Task HandleDecisionAsync(HttpClient client, ApprovalTelegramSettings.Destination destination,
        Uri origin, JsonElement callback, CancellationToken ct)
    {
        var callbackId = callback.GetProperty("id").GetString();
        var accepted = false;
        if (callback.GetProperty("from").GetProperty("id").GetInt64() == destination.ChatId &&
            callback.TryGetProperty("message", out var message) &&
            message.GetProperty("chat").GetProperty("type").GetString() == "private" &&
            message.GetProperty("chat").GetProperty("id").GetInt64() == destination.ChatId &&
            callback.TryGetProperty("data", out var data) && data.GetString() is { } value)
        {
            var parts = value.Split(':', 2);
            if (parts is [{ } decision, { } id] && decision is "yes" or "no" && Guid.TryParseExact(id, "N", out var requestId))
            {
                accepted = await queue.DecideAsync(requestId, $"Telegram ({destination.ChatId})", decision == "yes",
                    fromTelegram: true);
                if (accepted)
                {
                    using var edit = await ApprovalTelegramSettings.CallAsync(client, destination, "editMessageReplyMarkup",
                        new
                        {
                            chat_id = destination.ChatId,
                            message_id = message.GetProperty("message_id").GetInt64(),
                            reply_markup = new
                            {
                                inline_keyboard = new[] { new[]
                                {
                                    new { text = "Review in LabOps", url = new Uri(origin, $"/approvals/{requestId}").AbsoluteUri }
                                } }
                            }
                        }, ct);
                }
            }
        }

        using var reply = await ApprovalTelegramSettings.CallAsync(client, destination, "answerCallbackQuery",
            new { callback_query_id = callbackId, text = accepted ? "Decision recorded." : "This decision could not be applied. Open LabOps to review." }, ct);
    }
}
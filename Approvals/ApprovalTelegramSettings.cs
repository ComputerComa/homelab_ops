using System.Globalization;
using HomelabOps.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed class ApprovalTelegramSetting
{
    public int Id { get; init; }
    public long ChatId { get; set; }
    public required string EncryptedToken { get; set; }
}

public sealed class ApprovalTelegramSettings(IDbContextFactory<ApplicationDbContext> contexts,
    IDataProtectionProvider protection, IConfiguration config, IHttpClientFactory clients)
{
    private readonly IDataProtector secrets = (config["ApprovalWebhook:KeyDirectory"] is { Length: > 0 } directory
        ? DataProtectionProvider.Create(new DirectoryInfo(directory), options => options.SetApplicationName("HomelabOps.ApprovalTelegram"))
        : protection).CreateProtector("BotToken.v1");

    public async Task<long?> SavedChatAsync(CancellationToken ct) =>
        (await ReadAsync(ct))?.ChatId;

    internal async Task<Destination?> ReadAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var stored = await db.Set<ApprovalTelegramSetting>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (stored is not null)
            return new Destination(secrets.Unprotect(stored.EncryptedToken), stored.ChatId);

        return config["ApprovalTelegram:BotToken"] is { Length: > 0 } token &&
            long.TryParse(config["ApprovalTelegram:ChatId"], CultureInfo.InvariantCulture, out var chatId)
            ? new Destination(token, chatId) : null;
    }

    internal Uri? PublicOrigin =>
        Uri.TryCreate(config["ApprovalTelegram:PublicUrl"] ?? config["McpOAuth:Issuer"], UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    public async Task<string?> TestAndSaveAsync(string? token, long chatId, CancellationToken ct)
    {
        token = token?.Trim();
        if (string.IsNullOrEmpty(token))
            token = (await ReadAsync(ct))?.BotToken;
        var separator = token?.IndexOf(':') ?? -1;
        if (string.IsNullOrEmpty(token) || token.Length > 256 || separator < 1 || separator == token.Length - 1 ||
            !token[..separator].All(char.IsAsciiDigit) ||
            token.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not (':' or '_' or '-')))
            return "Enter the bot token from BotFather.";
        if (chatId == 0)
            return "Enter a Telegram chat ID.";
        if (PublicOrigin is not { } origin)
            return "LabOps needs a public HTTPS address before it can send review links.";

        using var client = clients.CreateClient("ApprovalTelegram");
        try
        {
            using var response = await SendAsync(client, new Destination(token, chatId), "LabOps Telegram test",
                new Uri(origin, "/approvals"), ct);
            if (!response.IsSuccessStatusCode)
                return $"Telegram returned HTTP {(int)response.StatusCode}. Check your token and chat ID, and tap Start in the bot chat.";
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        {
            return "LabOps could not reach Telegram. Try again.";
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var encrypted = secrets.Protect(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ApprovalTelegramSettings (Id, ChatId, EncryptedToken) VALUES (1, {chatId}, {encrypted})
            ON CONFLICT (Id) DO UPDATE SET ChatId = excluded.ChatId, EncryptedToken = excluded.EncryptedToken
            """, ct);
        return null;
    }

    internal static Task<HttpResponseMessage> SendAsync(HttpClient client, Destination destination, string message,
        Uri link, CancellationToken ct, Guid? requestId = null, bool canApprove = false)
    {
        var review = new InlineButton("Review in LabOps", link.AbsoluteUri);
        InlineButton[][] keyboard = requestId is { } id && destination.ChatId > 0
            ? [canApprove ? [new("Yes", CallbackData: $"yes:{id:N}"), new("No", CallbackData: $"no:{id:N}")]
                : [new("No", CallbackData: $"no:{id:N}")], [review]]
            : [[review]];

        return CallAsync(client, destination, "sendMessage", new
        {
            chat_id = destination.ChatId,
            text = message,
            link_preview_options = new { is_disabled = true },
            reply_markup = new { inline_keyboard = keyboard }
        }, ct);
    }

    internal static Task<HttpResponseMessage> CallAsync(HttpClient client, Destination destination, string method,
        object payload, CancellationToken ct) =>
        client.PostAsJsonAsync($"https://api.telegram.org/bot{Uri.EscapeDataString(destination.BotToken)}/{method}", payload, ct);

    internal sealed record Destination(string BotToken, long ChatId);
    internal sealed record InlineButton(
        [property: System.Text.Json.Serialization.JsonPropertyName("text")] string Text,
        [property: System.Text.Json.Serialization.JsonPropertyName("url"),
         System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Url = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("callback_data"),
         System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CallbackData = null);
}
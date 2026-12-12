using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TelegramDotnet.Cli;

/// <summary>
/// Minimal client for the Telegram Bot API (https://core.telegram.org/bots/api), HTTPS only.
/// </summary>
internal sealed class TelegramBotApi(HttpClient httpClient, string botToken)
{
    public const int MaxMessageLength = 4096;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public Task<TelegramUser> GetMeAsync(CancellationToken cancellationToken = default)
    {
        return CallAsync<TelegramUser>("getMe", new { }, cancellationToken);
    }

    public Task<TelegramUpdate[]> GetUpdatesAsync(long? offset, int timeoutSeconds, CancellationToken cancellationToken = default)
    {
        var request = new
        {
            Offset = offset,
            Timeout = timeoutSeconds,
            AllowedUpdates = new[] { "message", "callback_query" }
        };

        return CallAsync<TelegramUpdate[]>("getUpdates", request, cancellationToken);
    }

    public Task<TelegramMessage> SendMessageAsync(long chatId, string text, bool isSilent, object? replyMarkup = null, CancellationToken cancellationToken = default)
    {
        var request = new
        {
            ChatId = chatId,
            Text = text,
            DisableNotification = isSilent,
            ReplyMarkup = replyMarkup
        };

        return CallAsync<TelegramMessage>("sendMessage", request, cancellationToken);
    }

    /// <remarks>Omitting a reply markup removes any inline keyboard from the message.</remarks>
    public Task<TelegramMessage> EditMessageTextAsync(long chatId, long messageId, string text, CancellationToken cancellationToken = default)
    {
        var request = new
        {
            ChatId = chatId,
            MessageId = messageId,
            Text = text
        };

        return CallAsync<TelegramMessage>("editMessageText", request, cancellationToken);
    }

    public Task<bool> AnswerCallbackQueryAsync(string callbackQueryId, string? text = null, CancellationToken cancellationToken = default)
    {
        var request = new
        {
            CallbackQueryId = callbackQueryId,
            Text = text
        };

        return CallAsync<bool>("answerCallbackQuery", request, cancellationToken);
    }

    private async Task<TResult> CallAsync<TResult>(string method, object request, CancellationToken cancellationToken)
    {
        // The token is part of the URL; never let the URI reach logs or exception text.
        using HttpResponseMessage response = await httpClient
            .PostAsJsonAsync($"https://api.telegram.org/bot{botToken}/{method}", request, s_jsonOptions, cancellationToken)
            .ConfigureAwait(false);

        TelegramResponse<TResult>? body = await response.Content
            .ReadFromJsonAsync<TelegramResponse<TResult>>(s_jsonOptions, cancellationToken)
            .ConfigureAwait(false);

        if (body is not { Ok: true, Result: not null })
        {
            throw new TelegramApiException(method, (int)response.StatusCode, body?.Description ?? "no response body");
        }

        return body.Result;
    }
}

internal sealed class TelegramApiException(string method, int statusCode, string description)
    : Exception($"Telegram {method} failed ({statusCode}): {description}")
{
    public int StatusCode { get; } = statusCode;
}

internal sealed record TelegramResponse<TResult>(bool Ok, TResult? Result, string? Description);

internal sealed record TelegramUser(long Id, bool IsBot, string FirstName, string? Username);

internal sealed record TelegramChat(long Id, string Type);

internal sealed record TelegramMessage(long MessageId, TelegramUser? From, TelegramChat Chat, long Date, string? Text, TelegramMessage? ReplyToMessage);

internal sealed record TelegramCallbackQuery(string Id, TelegramUser From, TelegramMessage? Message, string? Data);

internal sealed record TelegramUpdate(long UpdateId, TelegramMessage? Message, TelegramCallbackQuery? CallbackQuery);

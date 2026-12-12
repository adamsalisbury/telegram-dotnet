using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AdamSalisbury.TelegramRelay.BotApi;

/// <summary>
/// A small client for the Telegram Bot API (https://core.telegram.org/bots/api), over HTTPS.
/// </summary>
/// <remarks>
/// <para>
/// Typed methods cover what TelegramRelay uses. Use <see cref="CallAsync{TResult}"/> for any other
/// Bot API method.
/// </para>
/// <para>
/// Flood control (429) is retried after Telegram's <c>retry_after</c>, up to
/// <see cref="MaxFloodRetries"/> times, while the wait is no longer than <see cref="MaxFloodWait"/>.
/// The bot token is part of every request URL. This client never puts URLs or the token in exceptions,
/// but HTTP handlers that log or trace request URLs will record it.
/// Thread-safe.
/// </para>
/// </remarks>
public sealed class TelegramBotClient : IDisposable
{
    /// <summary>The longest text Telegram accepts in one message.</summary>
    public const int MaxMessageLength = 4096;

    /// <summary>How many times a flood-controlled (429) call is retried.</summary>
    public const int MaxFloodRetries = 3;

    /// <summary>The longest flood-control wait that is retried rather than thrown.</summary>
    public static readonly TimeSpan MaxFloodWait = TimeSpan.FromSeconds(60);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _botToken;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates a client for the bot with <paramref name="botToken"/>, with its own <see cref="HttpClient"/>.</summary>
    /// <param name="botToken">The token from @BotFather.</param>
    public TelegramBotClient(string botToken)
        : this(botToken, null, null)
    {
    }

    /// <summary>Creates a client for the bot with <paramref name="botToken"/>.</summary>
    /// <param name="botToken">The token from @BotFather.</param>
    /// <param name="httpClient">
    /// An <see cref="HttpClient"/> to use; the caller keeps ownership. When <see langword="null"/>, the client
    /// creates and disposes its own. Its timeout must exceed the long-polling timeout. The bot token is part of
    /// every request URL, so do not pass a client whose handlers log or trace request URLs, such as an
    /// <c>IHttpClientFactory</c> client with its default logging.
    /// </param>
    /// <param name="timeProvider">The clock for flood-control waits; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    public TelegramBotClient(string botToken, HttpClient? httpClient, TimeProvider? timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(botToken);

        _botToken = botToken.Trim();
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The serialiser settings for Bot API payloads: snake_case names, nulls omitted. Read-only.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    /// <summary>Returns the bot's own user. Useful to check a token.</summary>
    public Task<User> GetMeAsync(CancellationToken cancellationToken = default)
    {
        return CallAsync<User>("getMe", new { }, cancellationToken);
    }

    /// <summary>Receives incoming updates by long polling.</summary>
    public async Task<IReadOnlyList<Update>> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await CallAsync<Update[]>("getUpdates", request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a plain-text message.</summary>
    public Task<Message> SendMessageAsync(SendMessageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallAsync<Message>("sendMessage", request, cancellationToken);
    }

    /// <summary>Replaces the text, and the buttons, of a message the bot sent.</summary>
    public Task<Message> EditMessageTextAsync(EditMessageTextRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallAsync<Message>("editMessageText", request, cancellationToken);
    }

    /// <summary>Acknowledges a button tap, so the user's client stops showing progress. Optionally shows a notice.</summary>
    public Task AnswerCallbackQueryAsync(AnswerCallbackQueryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallAsync<bool>("answerCallbackQuery", request, cancellationToken);
    }

    /// <summary>Calls any Bot API method.</summary>
    /// <typeparam name="TResult">The type of the response's <c>result</c>, deserialised with <see cref="JsonOptions"/>.</typeparam>
    /// <param name="method">The method name, for example <c>sendPhoto</c>.</param>
    /// <param name="request">The parameters, serialised with <see cref="JsonOptions"/> by their runtime type.</param>
    /// <param name="cancellationToken">A token to cancel the call.</param>
    /// <returns>The response's <c>result</c>.</returns>
    /// <exception cref="TelegramApiException">Telegram rejected the call, or did not return a Bot API response.</exception>
    /// <exception cref="HttpRequestException">The network failed.</exception>
    public async Task<TResult> CallAsync<TResult>(string method, object request, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(request);

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await SendOnceAsync<TResult>(method, request, cancellationToken).ConfigureAwait(false);
            }
            catch (TelegramApiException ex) when (ex.RetryAfter is TimeSpan wait && wait <= MaxFloodWait && attempt < MaxFloodRetries)
            {
                await Task.Delay(wait, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<TResult> SendOnceAsync<TResult>(string method, object request, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(request, request.GetType(), options: JsonOptions);

        // Absolute, not relative to a base: "bot123:ABC" would otherwise parse as a URI scheme.
        // Deliberately no HttpRequestMessage logging: the URL carries the token.
        using HttpResponseMessage response = await _httpClient
            .PostAsync(new Uri($"https://api.telegram.org/bot{_botToken}/{method}"), content, cancellationToken)
            .ConfigureAwait(false);

        BotApiResponse<TResult>? body;

        try
        {
            body = await response.Content
                .ReadFromJsonAsync<BotApiResponse<TResult>>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new TelegramApiException(method, (int)response.StatusCode, "the response was not a Bot API response", null, ex);
        }

        if (body is { Ok: true, Result: not null })
        {
            return body.Result;
        }

        TimeSpan? retryAfter = body?.Parameters?.RetryAfter is int seconds ? TimeSpan.FromSeconds(seconds) : null;
        throw new TelegramApiException(method, body?.ErrorCode ?? (int)response.StatusCode, body?.Description ?? "no description", retryAfter, null);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private sealed record BotApiResponse<TResult>(bool Ok, TResult? Result, int? ErrorCode, string? Description, ResponseParameters? Parameters);

    private sealed record ResponseParameters(int? RetryAfter);
}

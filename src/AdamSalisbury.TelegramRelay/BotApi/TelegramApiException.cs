namespace AdamSalisbury.TelegramRelay.BotApi;

/// <summary>
/// Telegram rejected a Bot API call, or answered with something that is not a Bot API response.
/// The message never contains the bot token.
/// </summary>
public sealed class TelegramApiException : Exception
{
    /// <summary>Creates an exception for a failed call to <paramref name="method"/>.</summary>
    public TelegramApiException(string method, int errorCode, string description)
        : this(method, errorCode, description, null, null)
    {
    }

    /// <summary>Creates an exception for a failed call to <paramref name="method"/>.</summary>
    /// <param name="method">The Bot API method.</param>
    /// <param name="errorCode">Telegram's error code.</param>
    /// <param name="description">Telegram's description.</param>
    /// <param name="retryAfter">For flood control: how long Telegram asked the caller to wait.</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public TelegramApiException(string method, int errorCode, string description, TimeSpan? retryAfter, Exception? innerException)
        : base($"Telegram {method} failed ({errorCode}): {description}", innerException)
    {
        Method = method;
        ErrorCode = errorCode;
        Description = description;
        RetryAfter = retryAfter;
    }

    /// <summary>The Bot API method that failed, for example <c>sendMessage</c>.</summary>
    public string Method { get; }

    /// <summary>Telegram's error code, which follows HTTP status codes (400, 401, 403, 409, 429, …).</summary>
    public int ErrorCode { get; }

    /// <summary>Telegram's description of the error.</summary>
    public string Description { get; }

    /// <summary>For flood control (429): how long Telegram asked the caller to wait.</summary>
    public TimeSpan? RetryAfter { get; }
}

namespace AdamSalisbury.TelegramRelay.BotApi;

/// <summary>Parameters for <c>getUpdates</c>.</summary>
public sealed record GetUpdatesRequest
{
    /// <summary>The first update to return. Every update with a lower id is confirmed and never returned again.</summary>
    public long? Offset { get; init; }

    /// <summary>The maximum number of updates to return (1–100).</summary>
    public int? Limit { get; init; }

    /// <summary>The long-polling timeout, in seconds. Zero returns at once.</summary>
    public int Timeout { get; init; }

    /// <summary>The update types to receive. Telegram remembers this between calls.</summary>
    public IReadOnlyList<string>? AllowedUpdates { get; init; }
}

/// <summary>Parameters for <c>sendMessage</c>.</summary>
public sealed record SendMessageRequest
{
    /// <summary>The target chat.</summary>
    public required long ChatId { get; init; }

    /// <summary>Plain text, 1–4096 characters.</summary>
    public required string Text { get; init; }

    /// <summary>Deliver without a notification sound.</summary>
    public bool? DisableNotification { get; init; }

    /// <summary>Buttons shown under the message.</summary>
    public InlineKeyboardMarkup? ReplyMarkup { get; init; }
}

/// <summary>Parameters for <c>editMessageText</c>.</summary>
public sealed record EditMessageTextRequest
{
    /// <summary>The chat that holds the message.</summary>
    public required long ChatId { get; init; }

    /// <summary>The message to edit.</summary>
    public required long MessageId { get; init; }

    /// <summary>The new text.</summary>
    public required string Text { get; init; }

    /// <summary>The new buttons. Leaving this empty removes any buttons.</summary>
    public InlineKeyboardMarkup? ReplyMarkup { get; init; }
}

/// <summary>Parameters for <c>answerCallbackQuery</c>.</summary>
public sealed record AnswerCallbackQueryRequest
{
    /// <summary>The <see cref="CallbackQuery.Id"/> being answered.</summary>
    public required string CallbackQueryId { get; init; }

    /// <summary>A short notice shown to the user, or nothing.</summary>
    public string? Text { get; init; }
}

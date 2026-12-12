namespace AdamSalisbury.TelegramRelay.BotApi;

// Subsets of the Telegram Bot API types (https://core.telegram.org/bots/api#available-types).
// Properties are PascalCase here and snake_case on the wire. Fields this library does not model
// are ignored when reading; to reach them, call TelegramBotClient.CallAsync with your own types.
// The types use init properties rather than positional records, so fields can be added without
// breaking compiled consumers.

/// <summary>A Telegram user or bot.</summary>
public sealed record User
{
    /// <summary>Unique identifier. For a private chat this equals the chat id.</summary>
    public required long Id { get; init; }

    /// <summary>Whether this user is a bot.</summary>
    public bool IsBot { get; init; }

    /// <summary>First name.</summary>
    public string FirstName { get; init; } = string.Empty;

    /// <summary>Username without the leading <c>@</c>, if set.</summary>
    public string? Username { get; init; }
}

/// <summary>A chat.</summary>
public sealed record Chat
{
    /// <summary>Unique identifier.</summary>
    public required long Id { get; init; }

    /// <summary>One of <c>private</c>, <c>group</c>, <c>supergroup</c> or <c>channel</c>.</summary>
    public string Type { get; init; } = string.Empty;
}

/// <summary>A message.</summary>
public sealed record Message
{
    /// <summary>Identifier, unique within the chat.</summary>
    public required long MessageId { get; init; }

    /// <summary>The sender; empty for messages sent to channels.</summary>
    public User? From { get; init; }

    /// <summary>The chat the message belongs to.</summary>
    public required Chat Chat { get; init; }

    /// <summary>Unix time, in seconds, when the message was sent. Zero for a message that is no longer accessible.</summary>
    public long Date { get; init; }

    /// <summary>The text of a text message.</summary>
    public string? Text { get; init; }

    /// <summary>The message this one replies to, if any.</summary>
    public Message? ReplyToMessage { get; init; }
}

/// <summary>A tap on an inline keyboard button.</summary>
public sealed record CallbackQuery
{
    /// <summary>Identifier; pass it to <see cref="TelegramBotClient.AnswerCallbackQueryAsync"/>.</summary>
    public required string Id { get; init; }

    /// <summary>The user who tapped the button.</summary>
    public required User From { get; init; }

    /// <summary>The message the button belongs to, if it is still accessible.</summary>
    public Message? Message { get; init; }

    /// <summary>The button's callback data.</summary>
    public string? Data { get; init; }
}

/// <summary>An incoming update. At most one of the optional properties is set.</summary>
public sealed record Update
{
    /// <summary>Sequential identifier.</summary>
    public required long UpdateId { get; init; }

    /// <summary>A new incoming message.</summary>
    public Message? Message { get; init; }

    /// <summary>A new inline keyboard button tap.</summary>
    public CallbackQuery? CallbackQuery { get; init; }
}

/// <summary>An inline keyboard shown under a message.</summary>
public sealed record InlineKeyboardMarkup
{
    /// <summary>Rows of buttons.</summary>
    public required IReadOnlyList<IReadOnlyList<InlineKeyboardButton>> InlineKeyboard { get; init; }
}

/// <summary>One inline keyboard button. Set exactly one of <see cref="Url"/> and <see cref="CallbackData"/>.</summary>
public sealed record InlineKeyboardButton
{
    /// <summary>The label.</summary>
    public required string Text { get; init; }

    /// <summary>A link to open.</summary>
    public Uri? Url { get; init; }

    /// <summary>1–64 bytes returned in a <see cref="CallbackQuery"/> when the button is tapped.</summary>
    public string? CallbackData { get; init; }
}

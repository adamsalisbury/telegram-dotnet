using System.Text;

namespace AdamSalisbury.TelegramRelay;

/// <summary>A message for the owner: plain text, optionally with buttons.</summary>
/// <param name="Text">The text. Longer than 4096 characters is sent as several messages; buttons go on the last.</param>
public sealed record Notification(string Text)
{
    /// <summary>Deliver without a notification sound.</summary>
    public bool IsSilent { get; init; }

    /// <summary>Buttons shown under the message, up to three per row.</summary>
    public IReadOnlyList<NotificationButton> Buttons { get; init; } = [];
}

/// <summary>A button under a <see cref="Notification"/>: either a link or an action handled by an <see cref="IUpdateHandler"/>.</summary>
public sealed record NotificationButton
{
    /// <summary>The longest callback data Telegram accepts, in UTF-8 bytes.</summary>
    public const int MaxCallbackDataBytes = 64;

    private NotificationButton(string label, Uri? url, string? callbackData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Label = label;
        Url = url;
        CallbackData = callbackData;
    }

    /// <summary>The button's label.</summary>
    public string Label { get; }

    /// <summary>For a link button: the address it opens.</summary>
    public Uri? Url { get; }

    /// <summary>For an action button: the data delivered to handlers when it is tapped.</summary>
    public string? CallbackData { get; }

    /// <summary>A button that opens <paramref name="url"/>.</summary>
    public static NotificationButton Link(string label, Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return new NotificationButton(label, url, null);
    }

    /// <summary>
    /// A button that delivers <paramref name="callbackData"/> to the bot's handlers when tapped,
    /// for example <c>"resolve:1234"</c>. Handle it with an <see cref="IUpdateHandler"/> or a <see cref="CallbackHandler"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The data is empty, longer than 64 UTF-8 bytes, or uses the reserved <c>trq:</c> prefix.</exception>
    public static NotificationButton Action(string label, string callbackData)
    {
        ArgumentException.ThrowIfNullOrEmpty(callbackData);

        if (Encoding.UTF8.GetByteCount(callbackData) > MaxCallbackDataBytes)
        {
            throw new ArgumentException($"Callback data is limited to {MaxCallbackDataBytes} UTF-8 bytes.", nameof(callbackData));
        }

        if (callbackData.StartsWith(TelegramRelayBot.QuestionCallbackPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The '{TelegramRelayBot.QuestionCallbackPrefix}' prefix is reserved for questions.", nameof(callbackData));
        }

        return new NotificationButton(label, null, callbackData);
    }
}

/// <summary>A question for the owner.</summary>
/// <param name="Text">The question, at most <see cref="MaxLength"/> characters.</param>
public sealed record Question(string Text)
{
    /// <summary>The longest question text; the rest of a message is kept for the answer shown beneath it.</summary>
    public const int MaxLength = 3500;

    /// <summary>The most choices a question can offer.</summary>
    public const int MaxChoices = 12;

    /// <summary>
    /// Buttons to choose from. When empty, the owner answers by typing a reply.
    /// When set, the owner can still answer by replying to the question directly.
    /// </summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>How long to wait for an answer. Ten minutes by default.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Text) || Text.Length > MaxLength)
        {
            throw new ArgumentException($"A question must have 1–{MaxLength} characters.", nameof(Text));
        }

        if (Choices.Count > MaxChoices || Choices.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"A question can offer at most {MaxChoices} non-empty choices.", nameof(Choices));
        }

        if (Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Timeout), Timeout, "The timeout must be positive.");
        }
    }
}

/// <summary>The owner's answer to a <see cref="Question"/>.</summary>
/// <param name="Text">The chosen choice, or the text the owner typed.</param>
/// <param name="ChoiceIndex">The index into <see cref="Question.Choices"/> when a button was tapped; otherwise <see langword="null"/>.</param>
public sealed record Answer(string Text, int? ChoiceIndex);

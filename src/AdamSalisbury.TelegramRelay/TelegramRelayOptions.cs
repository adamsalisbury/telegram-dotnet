namespace AdamSalisbury.TelegramRelay;

/// <summary>Settings for a <see cref="TelegramRelayBot"/>.</summary>
public sealed class TelegramRelayOptions
{
    /// <summary>The configuration key, or environment variable, for <see cref="BotToken"/>.</summary>
    public const string BotTokenKey = "TELEGRAM_BOT_TOKEN";

    /// <summary>The configuration key, or environment variable, for <see cref="OwnerChatId"/>.</summary>
    public const string OwnerChatIdKey = "TELEGRAM_OWNER_CHAT_ID";

    /// <summary>The bot token from @BotFather. Treat it as a password.</summary>
    public string BotToken { get; set; } = string.Empty;

    /// <summary>
    /// The chat the bot serves: usually the owner's private chat with the bot, or a group.
    /// Notifications and questions go here, and updates from every other chat are ignored.
    /// </summary>
    public long OwnerChatId { get; set; }

    /// <summary>How long each <c>getUpdates</c> call waits for something to arrive (1–50 seconds). 25 seconds by default.</summary>
    public TimeSpan LongPollTimeout { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>
    /// With dependency injection: start polling when the host starts, so handlers receive updates.
    /// <see langword="true"/> by default. When <see langword="false"/>, polling starts with the first question.
    /// </summary>
    public bool StartPollingOnStartup { get; set; } = true;

    /// <summary>Returns every problem with these settings; empty when they are valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(BotToken))
        {
            problems.Add($"{nameof(BotToken)} is required (set {BotTokenKey}).");
        }

        if (OwnerChatId == 0)
        {
            problems.Add($"{nameof(OwnerChatId)} is required (set {OwnerChatIdKey}).");
        }

        if (LongPollTimeout < TimeSpan.FromSeconds(1) || LongPollTimeout > TimeSpan.FromSeconds(50))
        {
            problems.Add($"{nameof(LongPollTimeout)} must be between 1 and 50 seconds.");
        }

        return problems;
    }
}

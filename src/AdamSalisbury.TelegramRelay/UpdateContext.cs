using AdamSalisbury.TelegramRelay.BotApi;

namespace AdamSalisbury.TelegramRelay;

/// <summary>An incoming update, with helpers for responding to it.</summary>
public sealed class UpdateContext
{
    internal UpdateContext(Update update, TelegramRelayBot bot)
    {
        Update = update;
        Bot = bot;
        (Command, CommandArguments) = ParseCommand(update.Message?.Text);
    }

    /// <summary>The raw update.</summary>
    public Update Update { get; }

    /// <summary>The bot that received the update; use <see cref="TelegramRelayBot.Client"/> for any other Bot API call.</summary>
    public TelegramRelayBot Bot { get; }

    /// <summary>The incoming message, when the update is a message.</summary>
    public Message? Message => Update.Message;

    /// <summary>The button tap, when the update is a callback query.</summary>
    public CallbackQuery? CallbackQuery => Update.CallbackQuery;

    /// <summary>For a command such as <c>/status@my_bot now</c>: <c>status</c>. Otherwise <see langword="null"/>.</summary>
    public string? Command { get; }

    /// <summary>For a command such as <c>/status now</c>: <c>now</c>. Otherwise empty.</summary>
    public string CommandArguments { get; }

    internal bool IsCallbackAnswered { get; private set; }

    /// <summary>Sends <paramref name="text"/> to the owner's chat.</summary>
    public Task<IReadOnlyList<Message>> ReplyAsync(string text, CancellationToken cancellationToken = default)
    {
        return Bot.NotifyAsync(new Notification(text), cancellationToken);
    }

    /// <summary>Acknowledges the button tap, optionally showing <paramref name="text"/> as a brief notice.</summary>
    /// <exception cref="InvalidOperationException">The update is not a button tap.</exception>
    public async Task AnswerCallbackAsync(string? text = null, CancellationToken cancellationToken = default)
    {
        CallbackQuery query = CallbackQuery ?? throw new InvalidOperationException("The update is not a button tap.");

        await Bot.Client
            .AnswerCallbackQueryAsync(new AnswerCallbackQueryRequest { CallbackQueryId = query.Id, Text = text }, cancellationToken)
            .ConfigureAwait(false);

        IsCallbackAnswered = true;
    }

    private static (string? Command, string Arguments) ParseCommand(string? text)
    {
        if (text is null || !text.StartsWith('/') || text.Length == 1)
        {
            return (null, string.Empty);
        }

        int space = text.IndexOfAny([' ', '\n']);
        string head = space < 0 ? text[1..] : text[1..space];
        string arguments = space < 0 ? string.Empty : text[(space + 1)..].Trim();

        // "/status@my_bot" addresses a specific bot in a group.
        int at = head.IndexOf('@', StringComparison.Ordinal);
        string command = at < 0 ? head : head[..at];

        return command.Length == 0 ? (null, string.Empty) : (command, arguments);
    }
}

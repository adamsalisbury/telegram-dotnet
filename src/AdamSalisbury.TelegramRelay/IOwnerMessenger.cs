using AdamSalisbury.TelegramRelay.BotApi;

namespace AdamSalisbury.TelegramRelay;

/// <summary>Reaches the bot's owner: one chat, set by <see cref="TelegramRelayOptions.OwnerChatId"/>.</summary>
public interface IOwnerMessenger
{
    /// <summary>Sends a notification to the owner.</summary>
    /// <param name="notification">The text and, optionally, buttons.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The messages sent: more than one when the text exceeds 4096 characters.</returns>
    /// <exception cref="TelegramApiException">Telegram rejected the message.</exception>
    /// <exception cref="HttpRequestException">The network failed.</exception>
    Task<IReadOnlyList<Message>> NotifyAsync(Notification notification, CancellationToken cancellationToken = default);

    /// <summary>Asks the owner a question and waits for the answer.</summary>
    /// <param name="question">The question, its choices, and how long to wait.</param>
    /// <param name="cancellationToken">A token to stop waiting.</param>
    /// <returns>The answer, or <see langword="null"/> when <see cref="Question.Timeout"/> passes first.</returns>
    /// <remarks>
    /// Starts polling for updates if it is not already running. Many questions can be open at once.
    /// Once answered or expired, the question is edited to show the outcome and its buttons are removed.
    /// </remarks>
    /// <exception cref="TelegramApiException">Telegram rejected the question.</exception>
    /// <exception cref="HttpRequestException">The network failed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    Task<Answer?> AskAsync(Question question, CancellationToken cancellationToken = default);
}

/// <summary>Convenience overloads for <see cref="IOwnerMessenger"/>.</summary>
public static class OwnerMessengerExtensions
{
    /// <summary>Sends <paramref name="text"/> to the owner.</summary>
    public static Task<IReadOnlyList<Message>> NotifyAsync(this IOwnerMessenger messenger, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messenger);
        return messenger.NotifyAsync(new Notification(text), cancellationToken);
    }

    /// <summary>Asks a question with buttons for <paramref name="choices"/> and waits up to ten minutes.</summary>
    /// <returns>The chosen or typed answer, or <see langword="null"/> on timeout.</returns>
    public static async Task<string?> AskAsync(this IOwnerMessenger messenger, string text, IReadOnlyList<string> choices, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messenger);
        Answer? answer = await messenger.AskAsync(new Question(text) { Choices = choices }, cancellationToken).ConfigureAwait(false);
        return answer?.Text;
    }
}

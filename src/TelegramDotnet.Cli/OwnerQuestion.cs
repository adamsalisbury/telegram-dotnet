using System.Globalization;

namespace TelegramDotnet.Cli;

/// <summary>
/// Sends a question to the paired owner and waits for their answer: a tapped choice button,
/// or a text message in the paired chat. Updates from anyone else are ignored.
/// Callers must hold <see cref="UpdatesLock"/>.
/// </summary>
internal sealed class OwnerQuestion(TelegramBotApi api, long chatId)
{
    public const int MaxQuestionLength = 3500;
    public const int MaxChoices = 12;

    private const int ChoicesPerRow = 3;
    private const int MaxEchoedAnswerLength = 200;
    private const int LongPollSeconds = 25;

    /// <returns>The owner's answer; throws <see cref="OperationCanceledException"/> when the token fires first.</returns>
    public async Task<string> AskAsync(string question, IReadOnlyList<string> choices, CancellationToken cancellationToken)
    {
        long offset = await DiscardPendingUpdatesAsync(cancellationToken);

        string prompt = choices.Count == 0 ? $"{question}\n\n💬 Reply in this chat" : question;
        TelegramMessage sent = await api.SendMessageAsync(chatId, prompt, false, BuildReplyMarkup(choices), cancellationToken);
        string? answer = null;

        try
        {
            answer = await WaitForAnswerAsync(sent, choices, offset, cancellationToken);
            return answer;
        }
        finally
        {
            string footer = answer is null
                ? "⌛ No answer (expired)"
                : $"✅ {Truncate(answer, MaxEchoedAnswerLength)}";

            await TryEditAsync(sent, $"{question}\n\n{footer}");
        }
    }

    /// <remarks>
    /// Free-text questions deliberately carry no markup: Telegram refuses to edit messages
    /// sent with a force-reply markup, which would leave them unmarked once answered or expired.
    /// </remarks>
    private static object? BuildReplyMarkup(IReadOnlyList<string> choices)
    {
        if (choices.Count == 0)
        {
            return null;
        }

        var rows = choices
            .Select((choice, index) => new { Text = choice, CallbackData = index.ToString(CultureInfo.InvariantCulture) })
            .Chunk(ChoicesPerRow)
            .ToArray();

        return new { InlineKeyboard = rows };
    }

    /// <summary>Forgets anything queued before the question, so a stale message is never taken as the answer.</summary>
    private async Task<long> DiscardPendingUpdatesAsync(CancellationToken cancellationToken)
    {
        // A negative offset returns only the newest update and forgets all earlier ones.
        TelegramUpdate[] newest = await api.GetUpdatesAsync(-1, 0, cancellationToken);

        if (newest is not [.., TelegramUpdate last])
        {
            return 0;
        }

        await DismissStaleButtonAsync(last, cancellationToken);
        await api.GetUpdatesAsync(last.UpdateId + 1, 0, cancellationToken);
        return last.UpdateId + 1;
    }

    private async Task<string> WaitForAnswerAsync(TelegramMessage sent, IReadOnlyList<string> choices, long offset, CancellationToken cancellationToken)
    {
        while (true)
        {
            TelegramUpdate[] updates = await api.GetUpdatesAsync(offset, LongPollSeconds, cancellationToken);

            foreach (TelegramUpdate update in updates)
            {
                offset = update.UpdateId + 1;

                string? answer = update switch
                {
                    { CallbackQuery: { } query } => await ReadChoiceAsync(query, sent, choices, cancellationToken),
                    { Message: { } message } => ReadText(message, sent),
                    _ => null
                };

                if (answer is not null)
                {
                    // Confirm the answering update so the next ask does not see it.
                    await api.GetUpdatesAsync(offset, 0, cancellationToken);
                    return answer;
                }
            }
        }
    }

    private async Task<string?> ReadChoiceAsync(TelegramCallbackQuery query, TelegramMessage sent, IReadOnlyList<string> choices, CancellationToken cancellationToken)
    {
        bool isOwner = query.From.Id == chatId;
        bool isThisQuestion = query.Message?.MessageId == sent.MessageId && query.Message.Chat.Id == chatId;

        if (isOwner
            && isThisQuestion
            && int.TryParse(query.Data, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            && index < choices.Count)
        {
            await api.AnswerCallbackQueryAsync(query.Id, cancellationToken: cancellationToken);
            return choices[index];
        }

        await api.AnswerCallbackQueryAsync(query.Id, "This question has expired.", cancellationToken);
        return null;
    }

    private string? ReadText(TelegramMessage message, TelegramMessage sent)
    {
        bool isFromOwner = message.Chat.Id == chatId && message.From?.Id == chatId;
        bool isAfterQuestion = message.ReplyToMessage?.MessageId == sent.MessageId || message.Date >= sent.Date;

        return isFromOwner && isAfterQuestion && message.Text is { Length: > 0 } text && !text.StartsWith('/')
            ? text
            : null;
    }

    private async Task DismissStaleButtonAsync(TelegramUpdate update, CancellationToken cancellationToken)
    {
        if (update.CallbackQuery is { } query)
        {
            await api.AnswerCallbackQueryAsync(query.Id, "This question has expired.", cancellationToken);
        }
    }

    private async Task TryEditAsync(TelegramMessage sent, string text)
    {
        try
        {
            // Deliberately not cancellable: this runs after Ctrl+C or timeout to expire the buttons.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await api.EditMessageTextAsync(chatId, sent.MessageId, text, timeout.Token);
        }
        catch (TelegramApiException ex)
        {
            Console.Error.WriteLine($"warning: could not update the question message: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            Console.Error.WriteLine($"warning: could not update the question message: {ex.HttpRequestError}");
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("warning: timed out updating the question message");
        }
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : $"{value[..maxLength]}…";
    }
}

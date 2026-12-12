using System.Collections.Concurrent;
using System.Globalization;
using AdamSalisbury.TelegramRelay.BotApi;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdamSalisbury.TelegramRelay;

/// <summary>
/// A Telegram bot that serves one owner chat: it sends notifications, asks questions and waits for
/// answers, and passes everything else the owner sends to <see cref="IUpdateHandler"/>s.
/// </summary>
/// <remarks>
/// <para>
/// Create one per bot token and keep it for the life of the application. With dependency injection,
/// <c>services.AddTelegramRelay()</c> does this and runs polling as a hosted service. Without it,
/// construct the bot directly and dispose it when done.
/// </para>
/// <para>
/// Telegram allows only one <c>getUpdates</c> poller per bot token. Two processes polling the same bot
/// interfere with each other, so run polling in one place only.
/// </para>
/// </remarks>
public sealed partial class TelegramRelayBot : IOwnerMessenger, IAsyncDisposable, IDisposable
{
    internal const string QuestionCallbackPrefix = "trq:";
    internal const string ExpiredNotice = "This question has expired.";

    private const int ButtonsPerRow = 3;
    private const int MaxEchoedAnswerLength = 200;

    private static readonly string[] s_allowedUpdates = ["message", "callback_query"];
    private static readonly TimeSpan s_initialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_maxBackoff = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan s_cleanupTimeout = TimeSpan.FromSeconds(10);

    private readonly long _ownerChatId;
    private readonly int _longPollSeconds;
    private readonly IReadOnlyList<IUpdateHandler> _handlers;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<long, PendingQuestion> _pendingQuestions = new();
    private readonly object _lifecycleSync = new();

    // Guarded by _lifecycleSync.
    private CancellationTokenSource? _pollingCancellation;
    private Task? _pollingTask;
    private Task _stopping = Task.CompletedTask;
    private bool _isDisposed;

    // Only touched by the polling loop, and loops never overlap (each waits for the previous stop).
    private long? _nextUpdateOffset;

    /// <summary>Creates a bot with no handlers, no logging, and its own <see cref="HttpClient"/>.</summary>
    /// <param name="options">The token, the owner chat and polling settings.</param>
    /// <exception cref="ArgumentException"><paramref name="options"/> are not valid.</exception>
    public TelegramRelayBot(TelegramRelayOptions options)
        : this(options, null, null, null, null)
    {
    }

    /// <summary>Creates a bot with update handlers, no logging, and its own <see cref="HttpClient"/>.</summary>
    /// <param name="options">The token, the owner chat and polling settings.</param>
    /// <param name="handlers">Handlers for incoming updates, run in order.</param>
    /// <exception cref="ArgumentException"><paramref name="options"/> are not valid.</exception>
    public TelegramRelayBot(TelegramRelayOptions options, IEnumerable<IUpdateHandler>? handlers)
        : this(options, handlers, null, null, null)
    {
    }

    /// <summary>Creates a bot.</summary>
    /// <param name="options">The token, the owner chat and polling settings.</param>
    /// <param name="handlers">Handlers for incoming updates, run in order; none when <see langword="null"/>.</param>
    /// <param name="logger">A logger; nothing is logged when <see langword="null"/>.</param>
    /// <param name="timeProvider">The clock for timeouts and back-off; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    /// <param name="httpClient">
    /// An <see cref="HttpClient"/> to use, which the caller keeps ownership of; one is created when <see langword="null"/>.
    /// See <see cref="TelegramBotClient(string, HttpClient?, TimeProvider?)"/> for the token-in-URL caveat.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="options"/> are not valid.</exception>
    public TelegramRelayBot(
        TelegramRelayOptions options,
        IEnumerable<IUpdateHandler>? handlers,
        ILogger<TelegramRelayBot>? logger,
        TimeProvider? timeProvider,
        HttpClient? httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);

        IReadOnlyList<string> problems = options.Validate();

        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", problems), nameof(options));
        }

        _ownerChatId = options.OwnerChatId;
        _longPollSeconds = (int)options.LongPollTimeout.TotalSeconds;
        _handlers = handlers?.ToArray() ?? [];
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Client = new TelegramBotClient(options.BotToken, httpClient, _timeProvider);
    }

    /// <summary>The underlying Bot API client, for anything this class does not cover.</summary>
    public TelegramBotClient Client { get; }

    /// <summary>The chat this bot serves.</summary>
    public long OwnerChatId => _ownerChatId;

    /// <summary>Whether polling has been started and not stopped.</summary>
    public bool IsPolling
    {
        get
        {
            lock (_lifecycleSync)
            {
                return _pollingTask is not null;
            }
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Message>> NotifyAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentException.ThrowIfNullOrWhiteSpace(notification.Text, nameof(notification));
        ThrowIfDisposed();

        IReadOnlyList<string> chunks = TextChunker.Split(notification.Text, TelegramBotClient.MaxMessageLength);
        InlineKeyboardMarkup? buttons = BuildButtons(notification.Buttons);
        List<Message> sent = new(chunks.Count);

        for (int i = 0; i < chunks.Count; i++)
        {
            var request = new SendMessageRequest
            {
                ChatId = _ownerChatId,
                Text = chunks[i],
                DisableNotification = notification.IsSilent ? true : null,
                ReplyMarkup = i == chunks.Count - 1 ? buttons : null
            };

            sent.Add(await Client.SendMessageAsync(request, cancellationToken).ConfigureAwait(false));
        }

        return sent;
    }

    /// <inheritdoc/>
    public async Task<Answer?> AskAsync(Question question, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        question.Validate();
        StartPolling();

        // A copy, so a caller reusing their list cannot change what a tap means.
        string[] choices = [.. question.Choices];
        string prompt = choices.Length == 0 ? $"{question.Text}\n\n💬 Reply to answer" : question.Text;

        var request = new SendMessageRequest
        {
            ChatId = _ownerChatId,
            Text = prompt,
            ReplyMarkup = BuildChoices(choices)
        };

        Message sent = await Client.SendMessageAsync(request, cancellationToken).ConfigureAwait(false);
        var pending = new PendingQuestion(sent.MessageId, sent.Date, choices);
        _pendingQuestions[sent.MessageId] = pending;
        Answer? answer = null;

        try
        {
            using var timeout = new CancellationTokenSource(question.Timeout, _timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

            try
            {
                answer = await pending.Completion.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                LogQuestionExpired(sent.MessageId);
            }
        }
        finally
        {
            _pendingQuestions.TryRemove(sent.MessageId, out _);

            // Settle the race with a late answer: if cancelling fails, the answer got there first.
            if (answer is null && !pending.TryCancel() && pending.Completion.IsCompletedSuccessfully)
            {
                answer = await pending.Completion.ConfigureAwait(false);
            }

            string footer = answer is null ? "⌛ No answer (expired)" : $"✅ {Truncate(answer.Text, MaxEchoedAnswerLength)}";
            await TryCloseQuestionAsync(sent.MessageId, $"{prompt}\n\n{footer}").ConfigureAwait(false);
        }

        return answer;
    }

    /// <summary>
    /// Starts polling for updates in the background. Does nothing if already polling.
    /// If a stop is still finishing, the new polling waits for it, so two loops never overlap.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The bot has been disposed.</exception>
    public void StartPolling()
    {
        lock (_lifecycleSync)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            if (_pollingTask is not null)
            {
                return;
            }

            var cancellation = new CancellationTokenSource();
            Task previousStop = _stopping;
            _pollingCancellation = cancellation;
            _pollingTask = Task.Run(() => RunPollingAsync(previousStop, cancellation.Token), CancellationToken.None);
        }
    }

    /// <summary>Stops polling and confirms the updates already handled, so they are not delivered again.</summary>
    public Task StopPollingAsync()
    {
        return StopPollingAsync(CancellationToken.None);
    }

    /// <summary>Stops polling and confirms the updates already handled, so they are not delivered again.</summary>
    /// <param name="cancellationToken">
    /// Stops waiting, for example when a host's shutdown timeout passes. Polling is still told to stop,
    /// and finishes in the background.
    /// </param>
    public Task StopPollingAsync(CancellationToken cancellationToken)
    {
        Task stopping;

        lock (_lifecycleSync)
        {
            if (_pollingTask is not null && _pollingCancellation is not null)
            {
                _stopping = StopCoreAsync(_pollingTask, _pollingCancellation);
                _pollingTask = null;
                _pollingCancellation = null;
            }

            stopping = _stopping;
        }

        return stopping.WaitAsync(cancellationToken);
    }

    /// <summary>Stops polling gracefully, confirming handled updates, and releases resources. Prefer this over <see cref="Dispose"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lifecycleSync)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
        }

        await StopPollingAsync().ConfigureAwait(false);
        Client.Dispose();
    }

    /// <summary>
    /// Signals polling to stop and releases resources without waiting. Updates handled since the last poll
    /// are not confirmed and may be delivered again; <see cref="DisposeAsync"/> avoids that.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? cancellation;

        lock (_lifecycleSync)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            cancellation = _pollingCancellation;
            _pollingTask = null;
            _pollingCancellation = null;
        }

        // Not disposed: the polling loop may still observe its token while it winds down.
        cancellation?.Cancel();
        Client.Dispose();
    }

    private async Task StopCoreAsync(Task pollingTask, CancellationTokenSource cancellation)
    {
        // Leave the caller's lock before running cancellation callbacks.
        await Task.Yield();
        await cancellation.CancelAsync().ConfigureAwait(false);
        await pollingTask.ConfigureAwait(false);
        cancellation.Dispose();

        await ConfirmHandledUpdatesAsync().ConfigureAwait(false);
        LogPollingStopped();
    }

    private async Task RunPollingAsync(Task previousStop, CancellationToken cancellationToken)
    {
        // Never two loops at once: wait for the previous stop, including its confirmation call.
        await previousStop.ConfigureAwait(false);
        LogPollingStarted();
        await PollAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        TimeSpan backoff = s_initialBackoff;

        while (!cancellationToken.IsCancellationRequested)
        {
            IReadOnlyList<Update> updates;

            try
            {
                var request = new GetUpdatesRequest
                {
                    Offset = _nextUpdateOffset,
                    Timeout = _longPollSeconds,
                    AllowedUpdates = s_allowedUpdates
                };

                updates = await Client.GetUpdatesAsync(request, cancellationToken).ConfigureAwait(false);
                backoff = s_initialBackoff;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Boundary: the loop must survive anything (HTTP handler faults, timeouts from resilience pipelines).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPollingFailed(ex, backoff);

                if (!await DelayAsync(backoff, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, s_maxBackoff.Ticks));
                continue;
            }

            foreach (Update update in updates)
            {
                await DispatchAsync(update, cancellationToken).ConfigureAwait(false);

                // Stopping may have cut this dispatch short; leave it unconfirmed so it is delivered again.
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _nextUpdateOffset = update.UpdateId + 1;
            }
        }
    }

    private async Task DispatchAsync(Update update, CancellationToken cancellationToken)
    {
        if (!IsFromOwnerChat(update))
        {
            LogIgnoredUpdate(update.UpdateId);
            return;
        }

        UpdateContext? context = null;

        try
        {
            if (update.CallbackQuery is { } query && await TryAnswerQuestionAsync(query, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (update.Message is { } message && TryAnswerQuestion(message))
            {
                return;
            }

            context = new UpdateContext(update, this);

            foreach (IUpdateHandler handler in _handlers)
            {
                if (await handler.HandleAsync(context, cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping; the caller leaves this update unconfirmed.
        }
#pragma warning disable CA1031 // Boundary: handlers are the consumer's code, and one bad update must not stop polling.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogDispatchFailed(ex, update.UpdateId);
        }
        finally
        {
            // Even if a handler threw, stop the owner's button spinning.
            if (context is { CallbackQuery: { } tap, IsCallbackAnswered: false })
            {
                await TryAnswerCallbackAsync(tap.Id).ConfigureAwait(false);
            }
        }
    }

    private bool IsFromOwnerChat(Update update)
    {
        return update switch
        {
            { Message: { } message } => message.Chat.Id == _ownerChatId,
            { CallbackQuery: { } query } => query.Message?.Chat.Id == _ownerChatId,
            _ => false
        };
    }

    private async Task<bool> TryAnswerQuestionAsync(CallbackQuery query, CancellationToken cancellationToken)
    {
        if (query.Data is not string data || !data.StartsWith(QuestionCallbackPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        bool isAnswered = query.Message is { } message
            && _pendingQuestions.TryGetValue(message.MessageId, out PendingQuestion? pending)
            && int.TryParse(data.AsSpan(QuestionCallbackPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            && index < pending.Choices.Count
            && pending.TryComplete(new Answer(pending.Choices[index], index));

        var request = new AnswerCallbackQueryRequest { CallbackQueryId = query.Id, Text = isAnswered ? null : ExpiredNotice };
        await Client.AnswerCallbackQueryAsync(request, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private bool TryAnswerQuestion(Message message)
    {
        if (message.Text is not { Length: > 0 } text || text.StartsWith('/'))
        {
            return false;
        }

        // A direct reply answers that question; anything else answers the newest open free-text question.
        PendingQuestion? target = message.ReplyToMessage is { } original
            ? _pendingQuestions.GetValueOrDefault(original.MessageId)
            : _pendingQuestions.Values
                .Where(p => p.Choices.Count == 0 && p.SentAt <= message.Date)
                .MaxBy(p => p.MessageId);

        return target?.TryComplete(new Answer(text, null)) ?? false;
    }

    private async Task TryAnswerCallbackAsync(string callbackQueryId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(s_cleanupTimeout, _timeProvider);
            var request = new AnswerCallbackQueryRequest { CallbackQueryId = callbackQueryId };
            await Client.AnswerCallbackQueryAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TelegramApiException or OperationCanceledException or ObjectDisposedException)
        {
            LogAnswerCallbackFailed(ex);
        }
    }

    private async Task TryCloseQuestionAsync(long messageId, string text)
    {
        try
        {
            // Not tied to the caller's token: this must still run after a timeout or cancellation.
            using var timeout = new CancellationTokenSource(s_cleanupTimeout, _timeProvider);
            var request = new EditMessageTextRequest { ChatId = _ownerChatId, MessageId = messageId, Text = text };
            await Client.EditMessageTextAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TelegramApiException or OperationCanceledException or ObjectDisposedException)
        {
            LogCloseQuestionFailed(ex, messageId);
        }
    }

    private async Task ConfirmHandledUpdatesAsync()
    {
        if (_nextUpdateOffset is not long offset)
        {
            return;
        }

        try
        {
            // Confirms every update below the offset; returns at most one newer update, which stays unconfirmed.
            using var timeout = new CancellationTokenSource(s_cleanupTimeout, _timeProvider);
            var request = new GetUpdatesRequest { Offset = offset, Limit = 1, Timeout = 0, AllowedUpdates = s_allowedUpdates };
            await Client.GetUpdatesAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TelegramApiException or OperationCanceledException or ObjectDisposedException)
        {
            LogConfirmFailed(ex);
        }
    }

    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_lifecycleSync)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
        }
    }

    private static InlineKeyboardMarkup? BuildChoices(string[] choices)
    {
        if (choices.Length == 0)
        {
            return null;
        }

        InlineKeyboardButton[][] rows = choices
            .Select((choice, index) => new InlineKeyboardButton
            {
                Text = choice,
                CallbackData = $"{QuestionCallbackPrefix}{index.ToString(CultureInfo.InvariantCulture)}"
            })
            .Chunk(ButtonsPerRow)
            .ToArray();

        return new InlineKeyboardMarkup { InlineKeyboard = rows };
    }

    private static InlineKeyboardMarkup? BuildButtons(IReadOnlyList<NotificationButton> buttons)
    {
        if (buttons.Count == 0)
        {
            return null;
        }

        InlineKeyboardButton[][] rows = buttons
            .Select(button => new InlineKeyboardButton { Text = button.Label, Url = button.Url, CallbackData = button.CallbackData })
            .Chunk(ButtonsPerRow)
            .ToArray();

        return new InlineKeyboardMarkup { InlineKeyboard = rows };
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : $"{value[..maxLength]}…";
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Telegram polling started")]
    private partial void LogPollingStarted();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Telegram polling stopped")]
    private partial void LogPollingStopped();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telegram polling failed; retrying in {Backoff}")]
    private partial void LogPollingFailed(Exception exception, TimeSpan backoff);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignored Telegram update {UpdateId} from outside the owner chat")]
    private partial void LogIgnoredUpdate(long updateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Handling Telegram update {UpdateId} failed")]
    private partial void LogDispatchFailed(Exception exception, long updateId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Telegram question {MessageId} expired unanswered")]
    private partial void LogQuestionExpired(long messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not mark Telegram question {MessageId} as closed")]
    private partial void LogCloseQuestionFailed(Exception exception, long messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not acknowledge a Telegram button tap")]
    private partial void LogAnswerCallbackFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not confirm handled Telegram updates")]
    private partial void LogConfirmFailed(Exception exception);

    private sealed class PendingQuestion(long messageId, long sentAt, IReadOnlyList<string> choices)
    {
        private readonly TaskCompletionSource<Answer> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long MessageId { get; } = messageId;

        public long SentAt { get; } = sentAt;

        public IReadOnlyList<string> Choices { get; } = choices;

        public Task<Answer> Completion => _completion.Task;

        public bool TryComplete(Answer answer)
        {
            return _completion.TrySetResult(answer);
        }

        public bool TryCancel()
        {
            return _completion.TrySetCanceled();
        }
    }
}

using System.Text.Json.Nodes;
using AdamSalisbury.TelegramRelay.BotApi;
using static AdamSalisbury.TelegramRelay.Tests.TelegramBotClientTests;

namespace AdamSalisbury.TelegramRelay.Tests;

public sealed class TelegramRelayBotTests : IAsyncLifetime
{
    private readonly FakeTelegram _telegram = new();
    private readonly List<IUpdateHandler> _handlers = [];
    private TelegramRelayBot? _bot;

    private TelegramRelayBot Bot => _bot ??= new TelegramRelayBot(
        new TelegramRelayOptions { BotToken = FakeTelegram.Token, OwnerChatId = FakeTelegram.OwnerChatId },
        _handlers,
        null,
        null,
        new HttpClient(_telegram));

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_bot is not null)
        {
            await _bot.DisposeAsync();
        }

        _telegram.Dispose();
    }

    [Fact]
    public void Invalid_options_are_rejected_with_every_problem()
    {
        var ex = Assert.Throws<ArgumentException>(() => new TelegramRelayBot(new TelegramRelayOptions()));

        Assert.Contains("TELEGRAM_BOT_TOKEN", ex.Message, StringComparison.Ordinal);
        Assert.Contains("TELEGRAM_OWNER_CHAT_ID", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notify_sends_to_the_owner_with_buttons()
    {
        var notification = new Notification("Disk full")
        {
            IsSilent = true,
            Buttons = [NotificationButton.Link("Open", new Uri("https://example.com/1")), NotificationButton.Action("Resolve", "resolve:1")]
        };

        await Bot.NotifyAsync(notification);

        JsonObject body = Assert.Single(_telegram.CallsTo("sendMessage"));
        Assert.Equal(FakeTelegram.OwnerChatId, body["chat_id"]!.GetValue<long>());
        Assert.True(body["disable_notification"]!.GetValue<bool>());
        JsonArray row = body["reply_markup"]!["inline_keyboard"]![0]!.AsArray();
        Assert.Equal(2, row.Count);
        Assert.Equal("resolve:1", row[1]!["callback_data"]!.GetValue<string>());
    }

    [Fact]
    public async Task Long_notifications_are_split_with_buttons_on_the_last_part()
    {
        var notification = new Notification(new string('x', 5000)) { Buttons = [NotificationButton.Action("Ack", "ack")] };

        IReadOnlyList<Message> sent = await Bot.NotifyAsync(notification);

        Assert.Equal(2, sent.Count);
        JsonObject[] bodies = [.. _telegram.CallsTo("sendMessage")];
        Assert.Equal(4096, bodies[0]["text"]!.GetValue<string>().Length);
        Assert.False(bodies[0].ContainsKey("reply_markup"));
        Assert.True(bodies[1].ContainsKey("reply_markup"));
    }

    [Fact]
    public void Action_buttons_reject_reserved_and_oversized_data()
    {
        Assert.Throws<ArgumentException>(() => NotificationButton.Action("x", "trq:0"));
        Assert.Throws<ArgumentException>(() => NotificationButton.Action("x", new string('a', 65)));
    }

    [Fact]
    public async Task Ask_returns_the_tapped_choice_and_closes_the_question()
    {
        _telegram.MessageSent += id => _telegram.EnqueueTap(FakeTelegram.OwnerChatId, id, "trq:1", "tap-1");

        Answer? answer = await Bot.AskAsync(new Question("Deploy?") { Choices = ["Yes", "No"] });

        Assert.Equal(new Answer("No", 1), answer);
        Assert.Contains(_telegram.CallsTo("answerCallbackQuery"), b => b["callback_query_id"]!.GetValue<string>() == "tap-1" && !b.ContainsKey("text"));
        JsonObject edit = Assert.Single(_telegram.CallsTo("editMessageText"));
        Assert.Equal("Deploy?\n\n✅ No", edit["text"]!.GetValue<string>());
        Assert.False(edit.ContainsKey("reply_markup"));
    }

    [Fact]
    public async Task Ask_accepts_a_typed_reply()
    {
        _telegram.MessageSent += _ => _telegram.EnqueueText(FakeTelegram.OwnerChatId, "rebase onto main");

        Answer? answer = await Bot.AskAsync(new Question("Which branch?"));

        Assert.Equal(new Answer("rebase onto main", null), answer);
        JsonObject question = Assert.Single(_telegram.CallsTo("sendMessage"));
        Assert.EndsWith("Reply to answer", question["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ask_ignores_other_chats_commands_and_older_messages()
    {
        _telegram.MessageSent += _ =>
        {
            _telegram.EnqueueText(FakeTelegram.StrangerChatId, "stranger says yes");
            _telegram.EnqueueText(FakeTelegram.OwnerChatId, "/status");
            _telegram.EnqueueText(FakeTelegram.OwnerChatId, "sent before the question", date: _telegram.UnixNow - 60);
            _telegram.EnqueueText(FakeTelegram.OwnerChatId, "the real answer");
        };

        Answer? answer = await Bot.AskAsync(new Question("Proceed?"));

        Assert.Equal("the real answer", answer?.Text);
    }

    [Fact]
    public async Task Concurrent_questions_are_answered_by_direct_replies()
    {
        long firstId = 0;
        long secondId = 0;
        _telegram.MessageSent += id =>
        {
            if (Interlocked.CompareExchange(ref firstId, id, 0) != 0)
            {
                secondId = id;
                _telegram.EnqueueText(FakeTelegram.OwnerChatId, "answer one", replyToMessageId: firstId);
                _telegram.EnqueueText(FakeTelegram.OwnerChatId, "answer two", replyToMessageId: secondId);
            }
        };

        Task<Answer?> first = Bot.AskAsync(new Question("First?"));
        await WaitUntilAsync(() => Volatile.Read(ref firstId) != 0);
        Task<Answer?> second = Bot.AskAsync(new Question("Second?"));

        Assert.Equal("answer one", (await first)?.Text);
        Assert.Equal("answer two", (await second)?.Text);
    }

    [Fact]
    public async Task Ask_returns_null_on_timeout_and_marks_the_question_expired()
    {
        Answer? answer = await Bot.AskAsync(new Question("Anyone?") { Choices = ["Yes"], Timeout = TimeSpan.FromMilliseconds(300) });

        Assert.Null(answer);
        JsonObject edit = Assert.Single(_telegram.CallsTo("editMessageText"));
        Assert.EndsWith("No answer (expired)", edit["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Taps_on_expired_questions_get_a_notice_and_reach_no_handler()
    {
        var handler = new RecordingHandler();
        _handlers.Add(handler);
        Bot.StartPolling();

        _telegram.EnqueueTap(FakeTelegram.OwnerChatId, messageId: 1, data: "trq:0", callbackId: "stale");

        await WaitUntilAsync(() => _telegram.CallsTo("answerCallbackQuery").Any());
        JsonObject body = _telegram.CallsTo("answerCallbackQuery").Single();
        Assert.Equal(TelegramRelayBot.ExpiredNotice, body["text"]!.GetValue<string>());
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task Handlers_receive_owner_updates_in_order_and_strangers_are_dropped()
    {
        var first = new RecordingHandler(handles: false);
        var second = new RecordingHandler(handles: true);
        var third = new RecordingHandler(handles: true);
        _handlers.AddRange([first, second, third]);
        Bot.StartPolling();

        _telegram.EnqueueText(FakeTelegram.StrangerChatId, "/status");
        _telegram.EnqueueText(FakeTelegram.OwnerChatId, "/status@relay_bot now please");

        await WaitUntilAsync(() => second.Seen.Count == 1);
        UpdateContext context = second.Seen.Single();
        Assert.Equal("status", context.Command);
        Assert.Equal("now please", context.CommandArguments);
        Assert.Single(first.Seen);
        Assert.Empty(third.Seen);
    }

    [Fact]
    public async Task Unacknowledged_taps_are_acknowledged_and_handler_failures_do_not_stop_polling()
    {
        int resolved = 0;
        _handlers.Add(new CommandHandler("boom", (_, _) => throw new InvalidOperationException("handler bug")));
        _handlers.Add(new CallbackHandler("resolve:", (_, data, _) =>
        {
            resolved = int.Parse(data, System.Globalization.CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        }));
        Bot.StartPolling();

        _telegram.EnqueueText(FakeTelegram.OwnerChatId, "/boom");
        _telegram.EnqueueTap(FakeTelegram.OwnerChatId, messageId: 5, data: "resolve:1234", callbackId: "tap-r");

        await WaitUntilAsync(() => _telegram.CallsTo("answerCallbackQuery").Any());
        Assert.Equal(1234, resolved);
        Assert.Equal("tap-r", _telegram.CallsTo("answerCallbackQuery").Single()["callback_query_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Stopping_confirms_handled_updates()
    {
        _handlers.Add(new RecordingHandler(handles: true));
        Bot.StartPolling();
        _telegram.EnqueueText(FakeTelegram.OwnerChatId, "hello");
        await WaitUntilAsync(() => ((RecordingHandler)_handlers[0]).Seen.Count == 1);

        await Bot.StopPollingAsync();

        JsonObject confirm = _telegram.CallsTo("getUpdates").Last();
        Assert.Equal(1, confirm["limit"]!.GetValue<int>());
        Assert.Equal(2, confirm["offset"]!.GetValue<long>());
        Assert.False(Bot.IsPolling);
    }

    [Fact]
    public async Task Polling_survives_unexpected_exceptions()
    {
        var handler = new RecordingHandler();
        _handlers.Add(handler);
        _telegram.ThrowOnce("getUpdates", new InvalidOperationException("resilience pipeline timeout"));
        Bot.StartPolling();

        _telegram.EnqueueText(FakeTelegram.OwnerChatId, "still alive?");

        await WaitUntilAsync(() => handler.Seen.Count == 1);
        Assert.True(Bot.IsPolling);
    }

    [Fact]
    public async Task Stop_then_start_never_runs_two_pollers_at_once()
    {
        Bot.StartPolling();
        await WaitUntilAsync(() => _telegram.CallsTo("getUpdates").Any());

        Task stopping = Bot.StopPollingAsync();
        Bot.StartPolling();
        await stopping;
        int callsAfterStop = _telegram.CallsTo("getUpdates").Count();
        await WaitUntilAsync(() => _telegram.CallsTo("getUpdates").Count() > callsAfterStop + 2);

        Assert.Equal(1, _telegram.MaxConcurrentGetUpdates);
    }

    [Fact]
    public async Task A_disposed_bot_refuses_work()
    {
        await Bot.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(Bot.StartPolling);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Bot.AskAsync(new Question("x")));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Bot.NotifyAsync(new Notification("x")));
    }

    [Fact]
    public async Task Taps_are_acknowledged_even_when_their_handler_throws()
    {
        _handlers.Add(new CallbackHandler("crash:", (_, _, _) => throw new InvalidOperationException("handler bug")));
        Bot.StartPolling();

        _telegram.EnqueueTap(FakeTelegram.OwnerChatId, messageId: 5, data: "crash:1", callbackId: "tap-c");

        await WaitUntilAsync(() => _telegram.CallsTo("answerCallbackQuery").Any());
        Assert.Equal("tap-c", _telegram.CallsTo("answerCallbackQuery").Single()["callback_query_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Question_choices_are_copied_so_later_changes_do_not_matter()
    {
        List<string> choices = ["Yes", "No"];
        _telegram.MessageSent += id =>
        {
            choices[1] = "Changed";
            _telegram.EnqueueTap(FakeTelegram.OwnerChatId, id, "trq:1");
        };

        Answer? answer = await Bot.AskAsync(new Question("Sure?") { Choices = choices });

        Assert.Equal("No", answer?.Text);
    }

    private sealed class RecordingHandler(bool handles = true) : IUpdateHandler
    {
        public List<UpdateContext> Seen { get; } = [];

        public Task<bool> HandleAsync(UpdateContext context, CancellationToken cancellationToken)
        {
            lock (Seen)
            {
                Seen.Add(context);
            }

            return Task.FromResult(handles);
        }
    }
}

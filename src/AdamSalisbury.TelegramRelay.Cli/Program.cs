using System.Text;
using System.Text.Json;
using AdamSalisbury.TelegramRelay;
using AdamSalisbury.TelegramRelay.BotApi;
using AdamSalisbury.TelegramRelay.Cli;

const int ExitOk = 0;
const int ExitUsage = 1;
const int ExitNotConfigured = 2;
const int ExitApiFailure = 3;
const int ExitNoAnswer = 4;

const int PairingMinutes = 5;
const int LongPollSeconds = 25;

const string Usage = """
    tg: reach the bot's owner on Telegram

      tg init                     read a bot token from stdin, verify it, save it
      tg pair <username>          wait for <username> to send /start to the bot; lock to that chat
      tg send [--silent] [text]   send text (or stdin when text is omitted or "-")
      tg ask [--choices "A,B"] [--timeout <seconds>] [question]
                                  ask and wait for the answer, printed on stdout;
                                  question from stdin when omitted; default timeout 600
      tg status                   show bot and pairing details (never the token)

    Exit codes: 0 ok, 1 usage, 2 not configured, 3 Telegram/network failure, 4 no answer in time.
    Settings: ~/.config/telegram-relay/settings.json (mode 600).
    Overrides: TELEGRAM_BOT_TOKEN, TELEGRAM_OWNER_CHAT_ID.
    """;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

CliSettings settings;

try
{
    settings = CliSettings.Load();
}
catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"error: cannot read {CliSettings.FilePath}: {ex.Message}");
    return ExitNotConfigured;
}

try
{
    return args switch
    {
        ["init"] => await InitAsync(cancellation.Token),
        ["pair", string username] => await PairAsync(username.TrimStart('@'), cancellation.Token),
        ["send", .. var rest] => await SendAsync(rest, cancellation.Token),
        ["ask", .. var rest] => await AskAsync(rest, cancellation.Token),
        ["status"] => await StatusAsync(cancellation.Token),
        ["--version"] => PrintVersion(),
        _ => PrintUsage()
    };
}
catch (TelegramApiException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return ExitApiFailure;
}
catch (HttpRequestException ex)
{
    Console.Error.WriteLine($"error: network failure talking to Telegram: {ex.HttpRequestError}");
    return ExitApiFailure;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("cancelled");
    return ExitApiFailure;
}

int PrintUsage()
{
    Console.Error.WriteLine(Usage);
    return ExitUsage;
}

int PrintVersion()
{
    Console.WriteLine(typeof(TelegramRelayBot).Assembly.GetName().Version?.ToString(3));
    return ExitOk;
}

async Task<int> InitAsync(CancellationToken cancellationToken)
{
    if (!Console.IsInputRedirected)
    {
        Console.Error.Write("Bot token (input hidden): ");
    }

    string token = (Console.IsInputRedirected ? Console.In.ReadLine() : ReadHidden())?.Trim() ?? string.Empty;

    if (token.Length == 0)
    {
        Console.Error.WriteLine("error: no token supplied");
        return ExitUsage;
    }

    using var client = new TelegramBotClient(token);
    User bot = await client.GetMeAsync(cancellationToken);
    (settings with { BotToken = token, OwnerChatId = null, OwnerUsername = null }).Save();

    Console.WriteLine($"ok: token verified for @{bot.Username}; saved to {CliSettings.FilePath}");
    Console.WriteLine($"next: run tg pair <your-username>, then open https://t.me/{bot.Username} and press Start");
    return ExitOk;
}

async Task<int> PairAsync(string username, CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(settings.BotToken))
    {
        Console.Error.WriteLine("error: no bot token; run: tg init");
        return ExitNotConfigured;
    }

    using var client = new TelegramBotClient(settings.BotToken);
    User bot = await client.GetMeAsync(cancellationToken);
    await using FileStream updatesLock = await UpdatesLock.AcquireAsync(cancellationToken);
    Console.WriteLine($"waiting up to {PairingMinutes} minutes for @{username} to message @{bot.Username} (send /start)…");

    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMinutes(PairingMinutes);
    long? offset = null;

    while (DateTimeOffset.UtcNow < deadline)
    {
        IReadOnlyList<Update> updates = await client.GetUpdatesAsync(
            new GetUpdatesRequest { Offset = offset, Timeout = LongPollSeconds, AllowedUpdates = ["message", "callback_query"] },
            cancellationToken);

        foreach (Update update in updates)
        {
            offset = update.UpdateId + 1;

            if (update.Message is { Chat.Type: "private", From.Username: string sender } message
                && sender.Equals(username, StringComparison.OrdinalIgnoreCase))
            {
                // Confirm the consumed updates so they are not delivered again.
                await client.GetUpdatesAsync(new GetUpdatesRequest { Offset = offset, Limit = 1 }, cancellationToken);

                (settings with { OwnerChatId = message.Chat.Id, OwnerUsername = sender }).Save();

                var request = new SendMessageRequest
                {
                    ChatId = message.Chat.Id,
                    Text = $"Paired with {Environment.MachineName}. Agents on this machine can now reach you here."
                };

                await client.SendMessageAsync(request, cancellationToken);
                Console.WriteLine($"ok: paired with @{sender} (chat {message.Chat.Id})");
                return ExitOk;
            }

            if (update.Message is { } ignored)
            {
                Console.Error.WriteLine($"ignored message from @{ignored.From?.Username ?? "unknown"}");
            }
        }
    }

    Console.Error.WriteLine("error: timed out waiting for /start");
    return ExitApiFailure;
}

async Task<int> SendAsync(string[] arguments, CancellationToken cancellationToken)
{
    bool isSilent = arguments.Contains("--silent");
    string[] words = [.. arguments.Where(a => a != "--silent")];
    string text = (await ReadTextAsync(words, cancellationToken)).TrimEnd();

    if (text.Length == 0)
    {
        Console.Error.WriteLine("error: empty message");
        return ExitUsage;
    }

    if (CreateBot() is not { } bot)
    {
        return ExitNotConfigured;
    }

    await using (bot)
    {
        IReadOnlyList<Message> sent = await bot.NotifyAsync(new Notification(text) { IsSilent = isSilent }, cancellationToken);

        foreach (Message message in sent)
        {
            Console.WriteLine($"sent: message {message.MessageId}");
        }
    }

    return ExitOk;
}

async Task<int> AskAsync(string[] arguments, CancellationToken cancellationToken)
{
    List<string> choices = [];
    List<string> words = [];
    int timeoutSeconds = 600;

    for (int i = 0; i < arguments.Length; i++)
    {
        switch (arguments[i])
        {
            case "--choices" when i + 1 < arguments.Length:
                choices.AddRange(arguments[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                break;
            case "--timeout" when i + 1 < arguments.Length && int.TryParse(arguments[i + 1], out int seconds) && seconds > 0:
                timeoutSeconds = seconds;
                i++;
                break;
            case "--choices" or "--timeout":
                return PrintUsage();
            default:
                words.Add(arguments[i]);
                break;
        }
    }

    string text = (await ReadTextAsync(words, cancellationToken)).Trim();

    if (text.Length == 0 || text.Length > Question.MaxLength || choices.Count > Question.MaxChoices)
    {
        Console.Error.WriteLine($"error: question must be 1–{Question.MaxLength} characters with at most {Question.MaxChoices} choices");
        return ExitUsage;
    }

    if (CreateBot() is not { } bot)
    {
        return ExitNotConfigured;
    }

    var timeout = TimeSpan.FromSeconds(timeoutSeconds);
    using var lockWait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    lockWait.CancelAfter(timeout);
    DateTimeOffset started = DateTimeOffset.UtcNow;
    FileStream updatesLock;

    try
    {
        updatesLock = await UpdatesLock.AcquireAsync(lockWait.Token);
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        await bot.DisposeAsync();
        Console.Error.WriteLine($"error: no answer within {timeoutSeconds} seconds (still waiting for another question)");
        return ExitNoAnswer;
    }

    // The lock is released only after the bot has stopped polling and confirmed its updates,
    // so the next tg ask never polls alongside this one.
    await using (updatesLock)
    await using (bot)
    {
        // Time spent waiting for the lock counts towards the timeout.
        TimeSpan remaining = timeout - (DateTimeOffset.UtcNow - started);
        var question = new Question(text) { Choices = choices, Timeout = remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1) };
        Answer? answer = await bot.AskAsync(question, cancellationToken);

        if (answer is null)
        {
            Console.Error.WriteLine($"error: no answer within {timeoutSeconds} seconds");
            return ExitNoAnswer;
        }

        Console.WriteLine(answer.Text);
        return ExitOk;
    }
}

async Task<int> StatusAsync(CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(settings.BotToken))
    {
        Console.Error.WriteLine("error: no bot token; run: tg init");
        return ExitNotConfigured;
    }

    using var client = new TelegramBotClient(settings.BotToken);
    User bot = await client.GetMeAsync(cancellationToken);
    string paired = settings.OwnerChatId is long id ? $"@{settings.OwnerUsername} (chat {id})" : "no";

    Console.WriteLine($"bot:      @{bot.Username} ({bot.Id})");
    Console.WriteLine($"paired:   {paired}");
    Console.WriteLine($"settings: {CliSettings.FilePath}");
    return ExitOk;
}

TelegramRelayBot? CreateBot()
{
    if (string.IsNullOrWhiteSpace(settings.BotToken))
    {
        Console.Error.WriteLine("error: no bot token; run: tg init");
        return null;
    }

    if (settings.OwnerChatId is not long ownerChatId)
    {
        Console.Error.WriteLine("error: not paired; run: tg pair <your-username>");
        return null;
    }

    return new TelegramRelayBot(new TelegramRelayOptions { BotToken = settings.BotToken, OwnerChatId = ownerChatId });
}

static async Task<string> ReadTextAsync(IReadOnlyList<string> words, CancellationToken cancellationToken)
{
    return words is [] or ["-"]
        ? await Console.In.ReadToEndAsync(cancellationToken)
        : string.Join(' ', words);
}

static string ReadHidden()
{
    var builder = new StringBuilder();

    while (true)
    {
        ConsoleKeyInfo key = Console.ReadKey(intercept: true);

        if (key.Key == ConsoleKey.Enter)
        {
            Console.Error.WriteLine();
            return builder.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (builder.Length > 0)
            {
                builder.Length--;
            }

            continue;
        }

        builder.Append(key.KeyChar);
    }
}

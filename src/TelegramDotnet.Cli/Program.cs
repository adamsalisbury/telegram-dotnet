using System.Text;
using TelegramDotnet.Cli;

const int ExitOk = 0;
const int ExitUsage = 1;
const int ExitNotConfigured = 2;
const int ExitApiFailure = 3;
const int ExitNoAnswer = 4;

const string Usage = """
    tg — send a Telegram message to the paired owner

      tg init                     read a bot token from stdin, verify it, save it
      tg pair <username>          wait for <username> to send /start to the bot; lock to that chat
      tg send [--silent] [text]   send text (or stdin when text is omitted or "-")
      tg ask [--choices "A,B"] [--timeout <seconds>] [question]
                                  ask and wait for the answer (printed on stdout);
                                  question from stdin when omitted; default timeout 600
      tg status                   show bot and pairing details (never the token)

    Exit codes: 0 ok, 1 usage, 2 not configured, 3 Telegram/network failure, 4 no answer in time.

    Settings: ~/.config/telegram-dotnet/settings.json (mode 600).
    Overrides: TELEGRAM_BOT_TOKEN, TELEGRAM_CHAT_ID.
    """;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
NotifierSettings settings = NotifierSettings.Load();

try
{
    return args switch
    {
        ["init"] => await InitAsync(cancellation.Token),
        ["pair", string username] => await PairAsync(username.TrimStart('@'), cancellation.Token),
        ["send", .. var rest] => await SendAsync(rest, cancellation.Token),
        ["ask", .. var rest] => await AskAsync(rest, cancellation.Token),
        ["status"] => await StatusAsync(cancellation.Token),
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

    TelegramUser bot = await new TelegramBotApi(httpClient, token).GetMeAsync(cancellationToken);
    (settings with { BotToken = token, ChatId = null, Username = null }).Save();

    Console.WriteLine($"ok: token verified for @{bot.Username}; saved to {NotifierSettings.FilePath}");
    Console.WriteLine($"next: open https://t.me/{bot.Username}, press Start, then run: tg pair <your-username>");
    return ExitOk;
}

async Task<int> PairAsync(string username, CancellationToken cancellationToken)
{
    if (!TryCreateApi(out TelegramBotApi? api))
    {
        return ExitNotConfigured;
    }

    TelegramUser bot = await api.GetMeAsync(cancellationToken);
    await using FileStream updatesLock = await UpdatesLock.AcquireAsync(cancellationToken);
    Console.WriteLine($"waiting up to 5 minutes for @{username} to message @{bot.Username} (send /start)…");

    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMinutes(5);
    long? offset = null;

    while (DateTimeOffset.UtcNow < deadline)
    {
        TelegramUpdate[] updates = await api.GetUpdatesAsync(offset, 25, cancellationToken);

        foreach (TelegramUpdate update in updates)
        {
            offset = update.UpdateId + 1;

            if (update.Message is { Chat.Type: "private", From.Username: string sender } message
                && sender.Equals(username, StringComparison.OrdinalIgnoreCase))
            {
                // Acknowledge consumed updates so they are not replayed.
                await api.GetUpdatesAsync(offset, 0, cancellationToken);

                (settings with { ChatId = message.Chat.Id, Username = sender }).Save();
                await api.SendMessageAsync(message.Chat.Id, $"Paired with {Environment.MachineName}. Agents on this machine can now reach you here.", false, cancellationToken: cancellationToken);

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

    string text = words is [] or ["-"]
        ? await Console.In.ReadToEndAsync(cancellationToken)
        : string.Join(' ', words);

    text = text.TrimEnd();

    if (text.Length == 0)
    {
        Console.Error.WriteLine("error: empty message");
        return ExitUsage;
    }

    if (!TryCreateApi(out TelegramBotApi? api))
    {
        return ExitNotConfigured;
    }

    if (settings.ChatId is not long chatId)
    {
        Console.Error.WriteLine("error: not paired; run: tg pair <your-username>");
        return ExitNotConfigured;
    }

    foreach (string chunk in Chunk(text, TelegramBotApi.MaxMessageLength))
    {
        TelegramMessage sent = await api.SendMessageAsync(chatId, chunk, isSilent, cancellationToken: cancellationToken);
        Console.WriteLine($"sent: message {sent.MessageId}");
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

    string question = words is [] or ["-"]
        ? await Console.In.ReadToEndAsync(cancellationToken)
        : string.Join(' ', words);

    question = question.Trim();

    if (question.Length == 0 || question.Length > OwnerQuestion.MaxQuestionLength || choices.Count > OwnerQuestion.MaxChoices)
    {
        Console.Error.WriteLine($"error: question must be 1–{OwnerQuestion.MaxQuestionLength} characters with at most {OwnerQuestion.MaxChoices} choices");
        return ExitUsage;
    }

    if (!TryCreateApi(out TelegramBotApi? api))
    {
        return ExitNotConfigured;
    }

    if (settings.ChatId is not long chatId)
    {
        Console.Error.WriteLine("error: not paired; run: tg pair <your-username>");
        return ExitNotConfigured;
    }

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

    try
    {
        await using FileStream updatesLock = await UpdatesLock.AcquireAsync(linked.Token);
        string answer = await new OwnerQuestion(api, chatId).AskAsync(question, choices, linked.Token);
        Console.WriteLine(answer);
        return ExitOk;
    }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
    {
        Console.Error.WriteLine($"error: no answer within {timeoutSeconds} seconds");
        return ExitNoAnswer;
    }
}

async Task<int> StatusAsync(CancellationToken cancellationToken)
{
    if (!TryCreateApi(out TelegramBotApi? api))
    {
        return ExitNotConfigured;
    }

    TelegramUser bot = await api.GetMeAsync(cancellationToken);
    Console.WriteLine($"bot:      @{bot.Username} ({bot.Id})");
    Console.WriteLine($"paired:   {(settings.ChatId is long id ? $"@{settings.Username} (chat {id})" : "no")}");
    Console.WriteLine($"settings: {NotifierSettings.FilePath}");
    return ExitOk;
}

bool TryCreateApi([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TelegramBotApi? api)
{
    api = string.IsNullOrWhiteSpace(settings.BotToken) ? null : new TelegramBotApi(httpClient, settings.BotToken);

    if (api is null)
    {
        Console.Error.WriteLine("error: no bot token; run: tg init");
    }

    return api is not null;
}

static IEnumerable<string> Chunk(string text, int size)
{
    int start = 0;

    while (start < text.Length)
    {
        int length = Math.Min(size, text.Length - start);

        // Avoid splitting a surrogate pair across messages.
        if (start + length < text.Length && char.IsHighSurrogate(text[start + length - 1]))
        {
            length--;
        }

        yield return text.Substring(start, length);
        start += length;
    }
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

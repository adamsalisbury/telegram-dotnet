# TelegramRelay

Your application can run a Telegram bot that reaches you. Use it to:

- **Send notifications and alerts**, with link and action buttons.
- **Ask a question and wait for the answer**, either a tapped choice or a typed reply.
- **Handle commands and button taps**, such as `/status` or a "Resolve" button.

It is built on the plain Telegram Bot API, over HTTPS, with long polling. It needs no webhooks, no public endpoint and no third-party dependencies, and targets .NET 8 and .NET 10.

| Package | What it is |
|---|---|
| [`TelegramRelay`](https://www.nuget.org/packages/TelegramRelay) | The library |
| [`TelegramRelay.Cli`](https://www.nuget.org/packages/TelegramRelay.Cli) | `tg`, a command-line tool for scripts and AI agents |

## Getting started

### 1. Create a bot (two minutes)

1. In Telegram, open [@BotFather](https://t.me/BotFather), send `/newbot`, and pick a name and a username ending in `bot`.
2. BotFather replies with a **token**, such as `123456789:AA…`. Treat it like a password: anyone who has it can control the bot.

### 2. Find your chat id

A bot can only message a chat that has messaged it first. The quickest way to link the bot to your chat is with the `tg` tool:

```sh
dotnet tool install -g TelegramRelay.Cli
tg init                   # paste the token (input is hidden)
tg pair your_username     # then open your bot in Telegram and press Start
tg status                 # shows the chat id
```

`tg pair` only accepts a private message from the username you give it.

### 3. Send your first message

```sh
dotnet add package TelegramRelay
```

```csharp
using AdamSalisbury.TelegramRelay;

await using var bot = new TelegramRelayBot(new TelegramRelayOptions
{
    BotToken = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN")!,
    OwnerChatId = 123456789
});

await bot.NotifyAsync("Hello from my app 👋");
```

## Using it in ASP.NET Core or a worker service

```csharp
using AdamSalisbury.TelegramRelay;

var builder = WebApplication.CreateBuilder(args);

// Reads TELEGRAM_BOT_TOKEN and TELEGRAM_OWNER_CHAT_ID from configuration
// (environment variables, appsettings.json, user secrets, …).
builder.Services.AddTelegramRelay();

var app = builder.Build();

app.MapPost("/deploy", async (IOwnerMessenger owner) =>
{
    await owner.NotifyAsync("Deployment started");
    return Results.Accepted();
});

app.Run();
```

`AddTelegramRelay` registers the following:

- `TelegramRelayBot` as a singleton.
- `IOwnerMessenger`, the interface to inject.
- A hosted service that polls for updates while the app runs.

Settings are checked when the host starts, so a missing token fails at startup, not at the first alert.

To set options in code, pass a delegate. It runs after configuration has been read, so it takes precedence:

```csharp
builder.Services.AddTelegramRelay(options =>
{
    options.BotToken = secrets.TelegramToken;
    options.OwnerChatId = 123456789;
});
```

## Notifications

```csharp
await owner.NotifyAsync(new Notification("""
    [billing-api] New error: SqlException in InvoiceWriter.SaveAsync
    Production · web-01 · 14 events in 5 minutes
    """)
{
    Buttons =
    [
        NotificationButton.Link("Open issue", new Uri("https://example.com/issues/1234")),
        NotificationButton.Action("Resolve", "resolve:1234")
    ]
});
```

- Text is sent as plain text, so it never needs escaping. Text longer than Telegram's 4,096-character limit is split into several messages, and the buttons go on the last one.
- `IsSilent = true` delivers the message without a notification sound.
- A **link** button opens a URL. An **action** button sends its data (up to 64 bytes) back to the bot when tapped; [handle it](#commands-and-buttons) with a callback handler.
- `NotifyAsync` returns the sent `Message`s, so you can edit one later through `bot.Client`.

## Questions

```csharp
Answer? answer = await owner.AskAsync(new Question("Deploy 2.4.0 to production?")
{
    Choices = ["Deploy", "Wait"],
    Timeout = TimeSpan.FromMinutes(15)
});

if (answer?.Text == "Deploy")
{
    // …
}
```

- With `Choices`, you tap a button. Without them, you type a reply.
- The result is `null` if `Timeout` passes first. The default timeout is ten minutes.
- When the question is answered or expires, its message is edited to show the outcome (`✅ Deploy` or `⌛ No answer (expired)`) and its buttons are removed. Taps on old buttons get an "expired" notice.
- Many questions can be open at once. To answer a particular one, reply to it directly. A message that isn't a reply answers the newest open free-text question.
- Only answers from the owner chat count, and only messages sent after the question.

The shorthand `await owner.AskAsync("Proceed?", ["Yes", "No"])` returns the answer text, or `null`.

## Commands and buttons

Anything you send the bot that isn't an answer goes to **update handlers**. Handlers are the extension point for whatever the bot should react to.

```csharp
builder.Services
    .AddTelegramRelay()
    .AddCommand("status", async (context, ct) =>
    {
        await context.ReplyAsync("All systems normal", ct);
    })
    .AddCallback("resolve:", async (context, issueId, ct) =>
    {
        await issues.ResolveAsync(issueId, ct);
        await context.AnswerCallbackAsync("Resolved", ct);   // brief notice in Telegram
    })
    .AddHandler<MyCustomHandler>();                        // implements IUpdateHandler
```

- Handlers run in the order they're added, until one returns `true`.
- `UpdateContext` gives you the raw `Update`, the parsed `Command` and `CommandArguments`, `ReplyAsync`, `AnswerCallbackAsync`, and the bot itself.
- Handlers only ever see updates from the owner chat.
- A handler that throws is logged and skipped, and polling carries on.
- Handlers run one at a time on the polling loop, so keep them short. Don't `await` a question inside a handler: its answer can't arrive until the handler returns.

## Without dependency injection

`TelegramRelayBot` works on its own. Pass handlers to its constructor, call `StartPolling()` to receive updates, and dispose it when you're done. `DisposeAsync` confirms the updates already handled, so they aren't delivered again. `AskAsync` starts polling by itself if it isn't already running.

```csharp
await using var bot = new TelegramRelayBot(options,
[
    new CommandHandler("ping", (context, ct) => context.ReplyAsync("pong", ct))
]);

bot.StartPolling();
```

For any Bot API method the library doesn't wrap, such as photos, documents or chat actions, use the client directly:

```csharp
await bot.Client.CallAsync<Message>("sendDice", new { ChatId = bot.OwnerChatId });   // sent as chat_id
```

## The `tg` command-line tool

`tg` lets shell scripts and AI coding agents reach you.

```sh
tg send "Build finished: 412 tests passed"
make test 2>&1 | tail -20 | tg send          # message from stdin
tg send --silent "Nightly backup complete"

answer=$(tg ask --choices "Yes,No" "Run the database migration on production?")
reply=$(tg ask --timeout 900 "Which branch should I rebase onto?")
```

- `tg ask` prints only the answer on stdout, so it can be captured.
- Concurrent `tg ask` calls take turns: Telegram allows one reader per bot.
- Settings live in `~/.config/telegram-relay/settings.json` (mode `600`). `TELEGRAM_BOT_TOKEN` and `TELEGRAM_OWNER_CHAT_ID` override them.

| Exit code | Meaning |
|---|---|
| 0 | Sent, or answered |
| 1 | Usage error or empty message |
| 2 | Not configured: run `tg init` and `tg pair` |
| 3 | Telegram or network failure |
| 4 | `tg ask`: no answer before the timeout |

## Settings

| Setting | Configuration key / environment variable | Default |
|---|---|---|
| `BotToken` | `TELEGRAM_BOT_TOKEN` | required |
| `OwnerChatId` | `TELEGRAM_OWNER_CHAT_ID` | required |
| `LongPollTimeout` | | 25 seconds (1–50) |
| `StartPollingOnStartup` | | `true`. With `false`, polling starts with the first question, and handlers receive nothing until then. |

## Security

- **The owner chat is the only chat the bot serves.** Notifications and questions go there. Updates from every other chat are dropped before any handler or question sees them. If the owner chat is a group, everyone in the group counts as the owner.
- **The token stays out of exceptions and logs.** Telegram requires it in the HTTPS request URL to `api.telegram.org`, and the library never puts it in exception messages or its own logs. But anything that logs or traces outgoing request URLs will record it. This includes an `IHttpClientFactory` client with default logging, and some OpenTelemetry HTTP instrumentation. If you pass your own `HttpClient`, make sure it does neither.
- **Keep the token secret.** Store it in user secrets, a key vault or an environment variable, never in source control. If it leaks, send `/revoke` to @BotFather and update your configuration.
- **Telegram is not end-to-end encrypted for bots.** Don't send secrets through the bot.

## Good to know

- **One poller per bot.** Telegram delivers updates to one `getUpdates` caller at a time. If two copies of an app poll with the same token, they interfere: they take each other's updates and get 409 conflicts. For several instances, use one bot per instance, or set `StartPollingOnStartup = false` on all but one.
- **Flood control is handled.** A 429 from Telegram is retried after the wait Telegram asks for, up to three times, with waits of up to a minute each.
- **Polling recovers by itself.** Network failures are logged, and polling retries with back-off from 1 second up to 60.

## Develop

```sh
dotnet build -c Release
dotnet test -c Release
dotnet pack -c Release -o artifacts
```

### Releasing

1. Bump `<Version>` in `Directory.Build.props` and commit it to `main`.
2. Tag and push: `git tag -a v1.0.1 -m "TelegramRelay 1.0.1" && git push origin v1.0.1`.

The `release` workflow then checks that the tag matches the version, builds, tests and packs, and pushes both packages and their symbols to nuget.org. It authenticates through nuget.org [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing), so no API key is stored anywhere.

## Licence

MIT. See [LICENSE](https://github.com/adamsalisbury/telegram-dotnet/blob/main/LICENSE).

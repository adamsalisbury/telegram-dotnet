# telegram-dotnet

`tg` is a small .NET 10 command-line tool. Agents on this machine use it to send a Telegram message to one paired owner, through a Telegram bot.

## Usage (agents)

```sh
tg send "Build finished: 42 tests passed"
some-command 2>&1 | tg send          # stdin
tg send --silent "low-priority note" # no notification sound
```

Messages are sent as plain text. Messages longer than 4096 characters are split into several messages.

### Asking the owner

```sh
answer=$(tg ask --choices "Yes,No" "Deploy to production?")
reply=$(tg ask --timeout 900 "Which branch should I rebase onto?")
```

`tg ask` sends the question and blocks until the owner answers. Only the answer is printed on stdout.

- With `--choices` (comma-separated, at most 12), the owner taps a button. Without it, the owner types a reply in the chat.
- The default timeout is 600 seconds.
- The question is edited to show the answer, or "expired" if no one answered in time. Buttons on old questions stop working.
- Only answers from the paired chat count. Anything queued before the question is discarded, so a stale message is never taken as the answer.
- Telegram allows only one reader of a bot's incoming messages at a time. Concurrent `tg ask` and `tg pair` calls queue on `~/.config/telegram-dotnet/updates.lock`, and the time spent waiting counts towards the timeout.

Exit codes:

| Code | Meaning |
|---|---|
| 0 | Sent or answered |
| 1 | Usage error or empty message |
| 2 | Not configured (no token, or not paired) |
| 3 | Telegram API or network failure |
| 4 | `tg ask`: no answer before the timeout |

## Setup

```sh
dotnet publish src/TelegramDotnet.Cli -c Release -o ~/.local/share/telegram-dotnet
ln -sf ~/.local/share/telegram-dotnet/tg ~/.local/bin/tg

tg init                 # paste the BotFather token (input is hidden, or pipe it in)
tg pair <username>      # then press Start on the bot in Telegram
tg status
```

## Security model

- All traffic goes over HTTPS to `api.telegram.org`. The token is never printed, and the request URL that contains it is never logged.
- The token and chat id are stored in `~/.config/telegram-dotnet/settings.json`. The file is mode `600` and its directory is `700`, and `tg` warns if the permissions are looser. The settings are never stored in the repo.
- `tg pair` only accepts a private chat from the named username. After pairing, `tg` sends only to that chat id. `tg ask` reads incoming messages only while a question is open, and only accepts answers from that chat.
- Anyone who has the token can send messages as the bot. To revoke a token, send `/revoke` to @BotFather, then run `tg init` again.
- Environment overrides: `TELEGRAM_BOT_TOKEN`, `TELEGRAM_CHAT_ID`.

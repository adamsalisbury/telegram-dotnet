using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AdamSalisbury.TelegramRelay.DependencyInjection;

/// <summary>Reads <c>TELEGRAM_BOT_TOKEN</c> and <c>TELEGRAM_OWNER_CHAT_ID</c> from configuration, or from the environment when there is none.</summary>
internal sealed class ConfigureTelegramRelayOptions(IConfiguration? configuration = null) : IConfigureOptions<TelegramRelayOptions>
{
    public void Configure(TelegramRelayOptions options)
    {
        string? token = Read(TelegramRelayOptions.BotTokenKey);
        string? chatId = Read(TelegramRelayOptions.OwnerChatIdKey);

        if (!string.IsNullOrWhiteSpace(token))
        {
            options.BotToken = token.Trim();
        }

        if (long.TryParse(chatId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ownerChatId))
        {
            options.OwnerChatId = ownerChatId;
        }
    }

    private string? Read(string key)
    {
        return configuration is null ? Environment.GetEnvironmentVariable(key) : configuration[key];
    }
}

internal sealed class ValidateTelegramRelayOptions : IValidateOptions<TelegramRelayOptions>
{
    public ValidateOptionsResult Validate(string? name, TelegramRelayOptions options)
    {
        IReadOnlyList<string> problems = options.Validate();
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}

internal sealed class TelegramRelayHostedService(TelegramRelayBot bot, IOptions<TelegramRelayOptions> options) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Value.StartPollingOnStartup)
        {
            bot.StartPolling();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // The host's token fires when its shutdown timeout passes; stop waiting then, not hang.
        return bot.StopPollingAsync(cancellationToken);
    }
}

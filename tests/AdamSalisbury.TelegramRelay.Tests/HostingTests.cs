using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AdamSalisbury.TelegramRelay.Tests;

public sealed class HostingTests
{
    [Fact]
    public void Options_come_from_configuration_and_the_delegate_wins()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [TelegramRelayOptions.BotTokenKey] = "from-config",
            [TelegramRelayOptions.OwnerChatIdKey] = "-100123"
        });
        builder.Services.AddTelegramRelay(options => options.BotToken = "from-code");

        using IHost host = builder.Build();
        TelegramRelayOptions options = host.Services.GetRequiredService<IOptions<TelegramRelayOptions>>().Value;

        Assert.Equal("from-code", options.BotToken);
        Assert.Equal(-100123, options.OwnerChatId);
    }

    [Fact]
    public void Registers_the_bot_the_messenger_and_handlers_in_order()
    {
        var services = new ServiceCollection();
        services
            .AddTelegramRelay(options =>
            {
                options.BotToken = FakeTelegram.Token;
                options.OwnerChatId = FakeTelegram.OwnerChatId;
            })
            .AddCommand("status", (_, _) => Task.CompletedTask)
            .AddCallback("resolve:", (_, _, _) => Task.CompletedTask);

        using ServiceProvider provider = services.BuildServiceProvider();

        var bot = provider.GetRequiredService<TelegramRelayBot>();
        Assert.Same(bot, provider.GetRequiredService<IOwnerMessenger>());
        IUpdateHandler[] handlers = [.. provider.GetServices<IUpdateHandler>()];
        Assert.IsType<CommandHandler>(handlers[0]);
        Assert.IsType<CallbackHandler>(handlers[1]);
        Assert.Single(provider.GetServices<IHostedService>());
    }

    [Fact]
    public async Task Missing_settings_fail_when_the_host_starts()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddTelegramRelay();
        using IHost host = builder.Build();

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(ex.Failures, f => f.Contains(TelegramRelayOptions.BotTokenKey, StringComparison.Ordinal));
    }
}

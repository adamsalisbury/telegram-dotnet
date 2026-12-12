using Microsoft.Extensions.DependencyInjection;

namespace AdamSalisbury.TelegramRelay.DependencyInjection;

/// <summary>Adds update handlers to a bot registered with <c>AddTelegramRelay</c>. Handlers run in the order added.</summary>
/// <param name="services">The service collection the bot is registered in.</param>
public sealed class TelegramRelayBuilder(IServiceCollection services)
{
    /// <summary>The service collection the bot is registered in.</summary>
    public IServiceCollection Services { get; } = services;

    /// <summary>Adds a handler, created once by dependency injection. Use <c>IServiceScopeFactory</c> inside it for scoped services.</summary>
    public TelegramRelayBuilder AddHandler<THandler>()
        where THandler : class, IUpdateHandler
    {
        Services.AddSingleton<IUpdateHandler, THandler>();
        return this;
    }

    /// <summary>Adds a handler for a command, such as <c>/status</c>.</summary>
    /// <param name="command">The command name, with or without the leading slash. Case-insensitive.</param>
    /// <param name="handle">Runs when the owner sends the command.</param>
    public TelegramRelayBuilder AddCommand(string command, Func<UpdateContext, CancellationToken, Task> handle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(handle);

        Services.AddSingleton<IUpdateHandler>(new CommandHandler(command, handle));
        return this;
    }

    /// <summary>Adds a handler for taps on action buttons whose callback data starts with <paramref name="dataPrefix"/>.</summary>
    /// <param name="dataPrefix">The callback data prefix, for example <c>"resolve:"</c>.</param>
    /// <param name="handle">Runs on a tap; receives the data after the prefix.</param>
    public TelegramRelayBuilder AddCallback(string dataPrefix, Func<UpdateContext, string, CancellationToken, Task> handle)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataPrefix);
        ArgumentNullException.ThrowIfNull(handle);

        Services.AddSingleton<IUpdateHandler>(new CallbackHandler(dataPrefix, handle));
        return this;
    }
}

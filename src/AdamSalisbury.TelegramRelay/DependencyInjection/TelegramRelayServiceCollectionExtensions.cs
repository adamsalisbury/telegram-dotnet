using AdamSalisbury.TelegramRelay;
using AdamSalisbury.TelegramRelay.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers TelegramRelay with dependency injection.</summary>
public static class TelegramRelayServiceCollectionExtensions
{
    /// <summary>
    /// Registers a <see cref="TelegramRelayBot"/> singleton, <see cref="IOwnerMessenger"/>, and a hosted
    /// service that polls for updates while the host runs.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">
    /// Sets options in code. It runs after configuration is read (keys <c>TELEGRAM_BOT_TOKEN</c> and
    /// <c>TELEGRAM_OWNER_CHAT_ID</c>, from any configuration source including environment variables), so it wins.
    /// </param>
    /// <returns>A builder for adding handlers.</returns>
    /// <remarks>Options are validated when the host starts.</remarks>
    public static TelegramRelayBuilder AddTelegramRelay(this IServiceCollection services, Action<TelegramRelayOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddOptions<TelegramRelayOptions>()
            .ValidateOnStart();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<TelegramRelayOptions>, ConfigureTelegramRelayOptions>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TelegramRelayOptions>, ValidateTelegramRelayOptions>());

        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new TelegramRelayBot(
            provider.GetRequiredService<IOptions<TelegramRelayOptions>>().Value,
            provider.GetServices<IUpdateHandler>(),
            provider.GetService<ILogger<TelegramRelayBot>>(),
            provider.GetRequiredService<TimeProvider>(),
            null));
        services.TryAddSingleton<IOwnerMessenger>(provider => provider.GetRequiredService<TelegramRelayBot>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, TelegramRelayHostedService>());

        return new TelegramRelayBuilder(services);
    }
}

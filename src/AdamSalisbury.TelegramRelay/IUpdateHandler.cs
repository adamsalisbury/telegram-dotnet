namespace AdamSalisbury.TelegramRelay;

/// <summary>
/// Handles incoming updates from the owner's chat: commands, messages and button taps.
/// This is the extension point for anything the bot should react to.
/// </summary>
/// <remarks>
/// <para>
/// Handlers run in registration order until one returns <see langword="true"/>. They only see updates
/// from the owner's chat, and never see answers to open questions. A handler that throws is logged
/// and skipped; polling carries on. A button tap no handler acknowledges is acknowledged automatically.
/// </para>
/// <para>
/// Handlers run one at a time on the polling loop, so keep them short. In particular, do not await
/// <see cref="IOwnerMessenger.AskAsync"/> inside a handler: the answer cannot arrive until the handler
/// returns. Start the question without awaiting it, or hand the work to a background queue.
/// </para>
/// </remarks>
public interface IUpdateHandler
{
    /// <summary>Handles one update.</summary>
    /// <param name="context">The update and helpers for replying.</param>
    /// <param name="cancellationToken">Cancelled when polling stops.</param>
    /// <returns><see langword="true"/> when the update is handled and later handlers should not see it.</returns>
    Task<bool> HandleAsync(UpdateContext context, CancellationToken cancellationToken);
}

/// <summary>Handles one command, such as <c>/status</c>, with a delegate.</summary>
/// <param name="command">The command name, with or without the leading slash. Case-insensitive.</param>
/// <param name="handle">Runs when the owner sends the command.</param>
public sealed class CommandHandler(string command, Func<UpdateContext, CancellationToken, Task> handle) : IUpdateHandler
{
    private readonly string _command = command.TrimStart('/');

    /// <inheritdoc/>
    public async Task<bool> HandleAsync(UpdateContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!string.Equals(context.Command, _command, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await handle(context, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Handles taps on action buttons whose callback data starts with a prefix, with a delegate.</summary>
/// <param name="dataPrefix">The callback data prefix, for example <c>"resolve:"</c>. Case-sensitive.</param>
/// <param name="handle">Runs on a tap; receives the data after the prefix.</param>
public sealed class CallbackHandler(string dataPrefix, Func<UpdateContext, string, CancellationToken, Task> handle) : IUpdateHandler
{
    /// <inheritdoc/>
    public async Task<bool> HandleAsync(UpdateContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.CallbackQuery?.Data is not string data || !data.StartsWith(dataPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        await handle(context, data[dataPrefix.Length..], cancellationToken).ConfigureAwait(false);
        return true;
    }
}

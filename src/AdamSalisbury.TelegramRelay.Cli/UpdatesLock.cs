namespace AdamSalisbury.TelegramRelay.Cli;

/// <summary>
/// A machine-wide exclusive lock around polling. Telegram allows one <c>getUpdates</c> poller per bot,
/// and each <c>tg ask</c> or <c>tg pair</c> process polls for itself, so they take turns.
/// The lock is released when the returned stream is disposed or the process exits.
/// </summary>
internal static class UpdatesLock
{
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(1);

    // How "another process holds the lock" surfaces: EAGAIN on Linux (11), EWOULDBLOCK on macOS (35),
    // and ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION on Windows. Any other I/O error is real.
    private static readonly int[] s_lockContentionResults = [11, 35, unchecked((int)0x80070020), unchecked((int)0x80070021)];

    public static async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        CliSettings.EnsureDirectory();

        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        string path = Path.Combine(CliSettings.DirectoryPath, "updates.lock");
        bool hasReportedWait = false;

        while (true)
        {
            try
            {
                return new FileStream(path, options);
            }
            catch (IOException ex) when (s_lockContentionResults.Contains(ex.HResult))
            {
                if (!hasReportedWait)
                {
                    Console.Error.WriteLine("waiting for another tg ask/pair to finish…");
                    hasReportedWait = true;
                }

                await Task.Delay(s_retryDelay, cancellationToken);
            }
        }
    }
}

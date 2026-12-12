namespace TelegramDotnet.Cli;

/// <summary>
/// Machine-wide exclusive lock around <c>getUpdates</c>. Telegram allows one poller per bot,
/// and confirming an offset discards updates for everyone, so concurrent readers must queue.
/// The lock is released when the returned stream is disposed or the process exits.
/// </summary>
internal static class UpdatesLock
{
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(1);

    public static async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        NotifierSettings.EnsureDirectory();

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

        string path = Path.Combine(NotifierSettings.DirectoryPath, "updates.lock");
        bool hasReportedWait = false;

        while (true)
        {
            try
            {
                return new FileStream(path, options);
            }
            catch (IOException)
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

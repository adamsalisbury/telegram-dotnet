using System.Globalization;
using System.Text.Json;
using AdamSalisbury.TelegramRelay;

namespace AdamSalisbury.TelegramRelay.Cli;

/// <summary>
/// The bot token and paired chat, stored owner-only in the user's configuration directory.
/// <c>TELEGRAM_BOT_TOKEN</c> and <c>TELEGRAM_OWNER_CHAT_ID</c> override the file.
/// </summary>
internal sealed record CliSettings(string? BotToken, long? OwnerChatId, string? OwnerUsername)
{
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "telegram-relay");

    public static string FilePath { get; } = Path.Combine(DirectoryPath, "settings.json");

    public static void EnsureDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(DirectoryPath);
        }
        else
        {
            Directory.CreateDirectory(DirectoryPath, OwnerOnlyDirectory);
        }
    }

    public static CliSettings Load()
    {
        CliSettings stored = new(null, null, null);

        if (File.Exists(FilePath))
        {
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(FilePath) & ~OwnerOnlyFile) != 0)
            {
                Console.Error.WriteLine($"warning: {FilePath} is readable by other users; run: chmod 600 {FilePath}");
            }

            stored = JsonSerializer.Deserialize<CliSettings>(File.ReadAllText(FilePath), s_jsonOptions) ?? stored;
        }

        string? environmentToken = Environment.GetEnvironmentVariable(TelegramRelayOptions.BotTokenKey);
        string? environmentChatId = Environment.GetEnvironmentVariable(TelegramRelayOptions.OwnerChatIdKey);

        return stored with
        {
            BotToken = string.IsNullOrWhiteSpace(environmentToken) ? stored.BotToken : environmentToken.Trim(),
            OwnerChatId = long.TryParse(environmentChatId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long chatId)
                ? chatId
                : stored.OwnerChatId
        };
    }

    public void Save()
    {
        EnsureDirectory();

        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, s_jsonOptions));
            return;
        }

        // Write a fresh owner-only file and rename it over the old one, so the token is never
        // in a file with looser permissions, even briefly, and a crash cannot leave half a file.
        string temporaryPath = $"{FilePath}.{Environment.ProcessId}.tmp";

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = OwnerOnlyFile
        };

        using (var stream = new FileStream(temporaryPath, options))
        {
            JsonSerializer.Serialize(stream, this, s_jsonOptions);
        }

        File.Move(temporaryPath, FilePath, overwrite: true);
    }
}

using System.Text.Json;

namespace TelegramDotnet.Cli;

/// <summary>
/// Bot token and paired chat, persisted owner-only under the user's config directory.
/// Environment variables <c>TELEGRAM_BOT_TOKEN</c> and <c>TELEGRAM_CHAT_ID</c> override the file.
/// </summary>
internal sealed record NotifierSettings(string? BotToken, long? ChatId, string? Username)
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
        "telegram-dotnet");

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

    public static NotifierSettings Load()
    {
        NotifierSettings stored = new(null, null, null);

        if (File.Exists(FilePath))
        {
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(FilePath) & ~OwnerOnlyFile) != 0)
            {
                Console.Error.WriteLine($"warning: {FilePath} is readable by other users; run: chmod 600 {FilePath}");
            }

            stored = JsonSerializer.Deserialize<NotifierSettings>(File.ReadAllText(FilePath), s_jsonOptions) ?? stored;
        }

        string? environmentToken = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
        string? environmentChatId = Environment.GetEnvironmentVariable("TELEGRAM_CHAT_ID");

        return stored with
        {
            BotToken = string.IsNullOrWhiteSpace(environmentToken) ? stored.BotToken : environmentToken.Trim(),
            ChatId = long.TryParse(environmentChatId, out long chatId) ? chatId : stored.ChatId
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

        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            UnixCreateMode = OwnerOnlyFile
        };

        using (var stream = new FileStream(FilePath, options))
        {
            JsonSerializer.Serialize(stream, this, s_jsonOptions);
        }

        // UnixCreateMode only applies to new files; tighten an existing one too.
        File.SetUnixFileMode(FilePath, OwnerOnlyFile);
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using AITranslate.Core.Platform;

namespace AITranslate.Core.Config;

public sealed class JsonConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Func<AppConfig> _defaultFactory;

    public string FilePath { get; }

    public JsonConfigStore(string filePath, Func<AppConfig>? defaultFactory = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Config file path must not be empty.", nameof(filePath));
        }

        FilePath = filePath;
        _defaultFactory = defaultFactory ?? AppConfig.CreateDefault;
    }

    public async Task<AppConfig> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return Normalize(_defaultFactory());
        }

        try
        {
            await using var stream = new FileStream(
                FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);

            var config = await JsonSerializer.DeserializeAsync<AppConfig>(
                stream,
                SerializerOptions,
                cancellationToken).ConfigureAwait(false);

            return config is null ? Normalize(_defaultFactory()) : Normalize(config);
        }
        catch (JsonException)
        {
            TryBackupCorruptFile();
            return Normalize(_defaultFactory());
        }
        catch (NotSupportedException)
        {
            TryBackupCorruptFile();
            return Normalize(_defaultFactory());
        }
    }

    public async Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    config,
                    SerializerOptions,
                    cancellationToken).ConfigureAwait(false);

                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    public const int DefaultAutoTranslateDebounceMs = 500;
    public const int MinAutoTranslateDebounceMs = 150;
    public const int MaxAutoTranslateDebounceMs = 3000;

    private static AppConfig Normalize(AppConfig config)
    {
        config.ThemeMode = NormalizeThemeMode(config.ThemeMode);
        config.AutoTranslateDebounceMs = NormalizeAutoTranslateDebounceMs(config.AutoTranslateDebounceMs);
        config.Hotkeys = NormalizeHotkeys(config.Hotkeys);
        config.Providers ??= [];
        config.Scenes ??= [];
        config.Glossary ??= [];
        return config;
    }

    public static int NormalizeAutoTranslateDebounceMs(int debounceMs)
    {
        if (debounceMs <= 0)
        {
            return DefaultAutoTranslateDebounceMs;
        }

        return Math.Clamp(debounceMs, MinAutoTranslateDebounceMs, MaxAutoTranslateDebounceMs);
    }

    public static HotkeyConfig NormalizeHotkeys(HotkeyConfig? hotkeys)
    {
        var source = hotkeys ?? HotkeyConfig.CreateDefault();
        return new HotkeyConfig
        {
            ShowHide = HotkeyParser.TryNormalize(source.ShowHide, out var showHide)
                ? showHide
                : HotkeyConfig.DefaultShowHide,
            SelectionTranslate = HotkeyParser.TryNormalize(source.SelectionTranslate, out var selection)
                ? selection
                : HotkeyConfig.DefaultSelectionTranslate,
            ScreenshotTranslate = HotkeyParser.TryNormalize(source.ScreenshotTranslate, out var screenshot)
                ? screenshot
                : HotkeyConfig.DefaultScreenshotTranslate
        };
    }

    public static string NormalizeThemeMode(string? themeMode)
    {
        if (string.IsNullOrWhiteSpace(themeMode))
        {
            return "System";
        }

        return themeMode.Trim().ToLowerInvariant() switch
        {
            "light" => "Light",
            "dark" => "Dark",
            "system" => "System",
            _ => "System"
        };
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                File.Copy(FilePath, $"{FilePath}.corrupt.bak", overwrite: true);
            }
        }
        catch
        {
            // Best-effort backup; never block recovery to defaults.
        }
    }

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure to preserve original exception.
        }
    }
}

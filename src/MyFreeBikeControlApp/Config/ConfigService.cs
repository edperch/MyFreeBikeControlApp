using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyFreeBikeControlApp.Config;

/// <summary>Outcome of loading configuration, including a corrupted-file warning (US-204).</summary>
public sealed record ConfigLoadResult(AppConfig Config, bool WasCorrupted, string? Warning);

/// <summary>
/// Loads and saves <c>config.json</c> under
/// <c>%AppData%/MyFreeBikeControlApp/</c> (US-204). A corrupted or unreadable
/// file falls back to the hardcoded defaults with a warning rather than
/// throwing. Saves are atomic (temp file + move) and never throw at the call
/// site — failures are reported so the engine can surface them as a status
/// message while keeping in-memory settings intact (US-304).
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ConfigDirectory { get; }
    public string ConfigPath { get; }
    public string CrashLogPath { get; }

    public ConfigService(string? overrideDirectory = null)
    {
        ConfigDirectory = overrideDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MyFreeBikeControlApp");
        ConfigPath = Path.Combine(ConfigDirectory, "config.json");
        CrashLogPath = Path.Combine(ConfigDirectory, "crash.log");
    }

    /// <summary>Loads config, falling back to defaults on a missing or corrupted file.</summary>
    public ConfigLoadResult Load()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                var fresh = AppConfig.CreateDefault();
                TrySave(fresh, out _); // best-effort seed; ignore failure here
                return new ConfigLoadResult(fresh, WasCorrupted: false, Warning: null);
            }

            string json = File.ReadAllText(ConfigPath);
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (config is null)
                return Corrupted("Configuration file was empty; reverted to defaults.");

            // A valid file with no bindings still counts as usable, but seed defaults
            // if the action map is entirely missing (older/blank file).
            if (config.ActionMap.Count == 0)
                config.ApplyDefaultActionMap();

            return new ConfigLoadResult(config, WasCorrupted: false, Warning: null);
        }
        catch (JsonException)
        {
            return Corrupted("Configuration file was corrupted; reverted to defaults.");
        }
        catch (IOException)
        {
            return Corrupted("Configuration file could not be read; using defaults.");
        }
        catch (UnauthorizedAccessException)
        {
            return Corrupted("Configuration file access was denied; using defaults.");
        }
    }

    private ConfigLoadResult Corrupted(string warning)
    {
        // Preserve the bad file for diagnostics rather than silently overwriting it.
        TryBackupCorruptFile();
        return new ConfigLoadResult(AppConfig.CreateDefault(), WasCorrupted: true, Warning: warning);
    }

    /// <summary>Atomically saves config. Returns false with a message on failure (never throws).</summary>
    public bool TrySave(AppConfig config, out string? error)
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            string json = JsonSerializer.Serialize(config, JsonOptions);
            string tempPath = ConfigPath + ".tmp";
            File.WriteAllText(tempPath, json);
            // Move is atomic on the same volume; overwrite the previous file.
            File.Move(tempPath, ConfigPath, overwrite: true);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Could not save settings: {ex.Message}";
            return false;
        }
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string backup = ConfigPath + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Copy(ConfigPath, backup, overwrite: true);
            }
        }
        catch { /* diagnostics only; ignore */ }
    }
}

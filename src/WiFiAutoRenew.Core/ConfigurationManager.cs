using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

/// <summary>管理資料夾位置、settings.json 與 state.json。</summary>
public sealed class ConfigurationManager(string dataDirectory, IAppLog log)
{
    /// <summary>測試時可用來改變資料夾位置，避免動到正式設定。</summary>
    public const string DataDirectoryVariable = "WIFIAUTORENEW_DATA_DIR";

    private string SettingsPath => Path.Combine(dataDirectory, "settings.json");
    private string StatePath => Path.Combine(dataDirectory, "state.json");

    public AppSettings Settings { get; private set; } = new();

    public static string DefaultDataDirectory =>
        Environment.GetEnvironmentVariable(DataDirectoryVariable) is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiAutoRenew");

    public AppSettings Load()
    {
        if (JsonFile.TryRead<AppSettings>(SettingsPath, out var loaded, out var corrupted))
        {
            Settings = loaded.Normalize();
        }
        else if (corrupted)
        {
            log.Warn("Settings File Corrupted, Using Defaults");
        }

        return Settings;
    }

    public void Save(AppSettings settings)
    {
        Settings = settings.Normalize();
        JsonFile.Write(SettingsPath, Settings);
    }

    public PersistedState LoadState()
    {
        if (JsonFile.TryRead<PersistedState>(StatePath, out var state, out var corrupted))
        {
            return state;
        }

        if (corrupted)
        {
            log.Warn("State File Corrupted, Starting Fresh");
        }

        return new PersistedState();
    }

    public void SaveState(PersistedState state)
    {
        try
        {
            JsonFile.Write(StatePath, state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"State Save Failed ({ex.GetType().Name})");
        }
    }
}

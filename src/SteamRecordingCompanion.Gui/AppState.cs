using SteamRecordingCompanion.Core.Configuration;

namespace SteamRecordingCompanion.Gui;

/// <summary>
/// Everything the app reads from and writes back to disk, gathered so a test can hand the window
/// a sandbox instead of the user's own settings.
/// </summary>
public sealed class AppState
{
    public required AppSettings Settings { get; init; }
    public required ProcessedClipLog Processed { get; init; }
    public required ClipNames Names { get; init; }
    public ClipEdits Edits { get; init; } = new();

    /// <summary>Null means the real file under <see cref="AppPaths.DataDirectory"/>.</summary>
    public string? SettingsPath { get; init; }
    public string? NamesPath { get; init; }
    public string? EditsPath { get; init; }

    /// <summary>False in tests: nothing is restored from, or sent to, YouTube.</summary>
    public bool UseYouTube { get; init; } = true;

    /// <summary>Warnings raised while loading, shown in the log once it exists.</summary>
    public List<string> LoadWarnings { get; } = new();

    public static AppState Load()
    {
        AppPaths.EnsureCreated();
        var warnings = new List<string>();

        var state = new AppState
        {
            Settings = AppSettings.Load(onError: warnings.Add),
            Processed = ProcessedClipLog.Load(onError: warnings.Add),
            Names = ClipNames.Load(onError: warnings.Add),
            Edits = ClipEdits.Load(onError: warnings.Add),
        };

        state.LoadWarnings.AddRange(warnings);
        return state;
    }

    public void SaveSettings(Action<string> onError) => Settings.Save(SettingsPath, onError);

    public void SaveNames(Action<string> onError) => Names.Save(NamesPath, onError);

    public void SaveEdits(Action<string> onError) => Edits.Save(EditsPath, onError);
}

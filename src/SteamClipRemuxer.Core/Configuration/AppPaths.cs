namespace SteamClipRemuxer.Core.Configuration;

/// <summary>
/// Where the app keeps its own state. Deliberately not beside the executable: a single-file
/// published app installed under Program Files cannot write there without elevation, which is
/// how the previous version silently failed to save settings.
/// </summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SteamClipRemuxer");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string YouTubeCredentialsFile => Path.Combine(DataDirectory, "youtube_credentials.json");
    public static string YouTubeTokenStore => Path.Combine(DataDirectory, "youtube_token");

    /// <summary>
    /// Which clips have already been handled. Kept with the app's own state rather than in the
    /// recording folder, so it survives clearing out clips and is not lost when Steam tidies up.
    /// </summary>
    public static string ProcessedClipsFile => Path.Combine(DataDirectory, "processed_clips.json");

    /// <summary>
    /// Names the user has given clips, overriding the generated one. Separate from the processed
    /// log because naming a clip says nothing about having handled it.
    /// </summary>
    public static string ClipNamesFile => Path.Combine(DataDirectory, "clip_names.json");

    /// <summary>Per-clip editing choices. See ClipEdits.</summary>
    public static string ClipEditsFile => Path.Combine(DataDirectory, "clip_edits.json");

    public static void EnsureCreated() => Directory.CreateDirectory(DataDirectory);
}

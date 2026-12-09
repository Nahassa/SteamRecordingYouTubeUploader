namespace SteamRecordingCompanion.Core.Configuration;

/// <summary>
/// Where the app keeps its own state. Deliberately not beside the executable: a single-file
/// published app installed under Program Files cannot write there without elevation, which is
/// how the previous version silently failed to save settings.
/// </summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Resolve(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    /// <summary>The folder name the app used while it was called Steam Clip Remuxer.</summary>
    public const string LegacyFolderName = "SteamClipRemuxer";

    public const string FolderName = "SteamRecordingCompanion";

    /// <summary>
    /// The app's folder under <paramref name="root"/>. The first time it runs under its new name,
    /// everything from the old folder - settings, the processed log, names, edits and the YouTube
    /// sign-in - is copied across, so the rename loses nothing. Copied, not moved: an older
    /// version run afterwards still finds its own state. The copy is made under a temporary name
    /// and renamed into place only when complete; if it fails, the old folder is used as it is.
    /// </summary>
    public static string Resolve(string root)
    {
        string current = Path.Combine(root, FolderName);
        string legacy = Path.Combine(root, LegacyFolderName);
        if (Directory.Exists(current) || !Directory.Exists(legacy)) return current;

        string staging = current + ".moving";
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            CopyTree(legacy, staging);
            Directory.Move(staging, current);
            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            return legacy;
        }
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string folder in Directory.GetDirectories(from))
            CopyTree(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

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

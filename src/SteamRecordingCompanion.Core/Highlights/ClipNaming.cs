using System.Globalization;
using System.Text.RegularExpressions;

namespace SteamRecordingCompanion.Core.Highlights;

/// <summary>
/// Names the file written for a Steam clip.
///
/// Needed because reading Steam's clip folders replaces the export step, and an unexported clip
/// has no name yet: the suggested name in clip.pb only appears once a clip has been exported at
/// least once, and on the samples measured it is the moment Save was pressed rather than the
/// moment the clip contains - 25 minutes adrift on one of them.
/// </summary>
public static class ClipNaming
{
    /// <summary>
    /// Default layout. The time is included because a title alone collides readily: two "Double
    /// kill" clips from one evening on the same map would otherwise fight over one filename.
    /// The timestamp is the clip's own recorded moment, taken from clip.pb, so re-running the
    /// batch produces the same name rather than a new one each time.
    /// </summary>
    public const string DefaultTemplate = "{game} - {recording_date} {recording_time} - {highlight}";

    /// <summary>
    /// Default layout for a compilation. It has no single highlight to name, so the moment of
    /// the earliest clip in it stands in - which keeps the name stable if the same set is built
    /// again.
    /// </summary>
    public const string DefaultCompilationTemplate =
        "{game} - Compilation - {recording_date} {recording_time} ({count} clips)";

    /// <summary>
    /// Default layout for a reel cut down to one clip's fights.
    ///
    /// Named for the match rather than for one fight in it. The usual source is a clip of a whole
    /// map, and the reel holds every fight in it, so "Quad kill" described one moment of the
    /// reel and had to be renamed by hand every time. The time stays in the file name, unlike the
    /// title: an output with the same name is overwritten, and two matches on one map in one
    /// evening must not share a file.
    /// </summary>
    public const string DefaultHighlightsTemplate =
        "{game} - {recording_date} {recording_time} - {map} - Highlights";

    /// <summary>The previous default, kept so a saved copy of it can be moved forward.</summary>
    public const string LegacyHighlightsTemplate = "{clip_name} - Highlights";

    public static string Expand(
        string template,
        string game,
        DateTimeOffset recordedAt,
        Highlight? highlight,
        int? count = null,
        string? clipName = null,
        int? fights = null)
    {
        string result = template
            .Replace("{game}", game)
            .Replace("{recording_date}", recordedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            // Colons are not legal in a Windows filename, so the time is hyphenated here rather
            // than left for the sanitiser to mangle into something unreadable.
            .Replace("{recording_time}", recordedAt.ToString("HH-mm-ss", CultureInfo.InvariantCulture))
            .Replace("{highlight}", highlight?.Label ?? "Clip")
            .Replace("{highlight_full}", highlight?.Describe() ?? "Clip")
            .Replace("{weapon}", highlight?.Weapon ?? string.Empty)
            .Replace("{map}", highlight?.Map ?? string.Empty)
            .Replace("{mode}", highlight?.Mode ?? string.Empty)
            .Replace("{round}", highlight?.Round?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
            .Replace("{kills}", highlight?.KillCount.ToString(CultureInfo.InvariantCulture) ?? "0")
            // Only a compilation has a count; elsewhere it collapses away with its separators.
            .Replace("{count}", count?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
            // The clip's own file name, as the clip file name template produced it. Only a reel
            // cut from a single clip has one.
            .Replace("{clip_name}", clipName ?? string.Empty)
            // Fights kept, which is not the same as clips joined: a reel spanning three clips
            // can hold seven fights, so {count} and {fights} are deliberately separate.
            .Replace("{fights}", fights?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

        return Sanitise(result);
    }

    /// <summary>
    /// Makes a name safe to write. Map names carry no awkward characters, but weapon names and
    /// anything a template pulls from Steam can, and a title is not worth an IOException.
    /// </summary>
    public static string Sanitise(string name)
    {
        var cleaned = new string(name.Select(c => Forbidden(c) ? ' ' : c).ToArray());

        // Collapse the gaps a blank placeholder leaves behind, so an absent weapon does not
        // produce "Counter-Strike 2 -  - Double kill".
        cleaned = Regex.Replace(cleaned, @"\s+", " ");
        cleaned = Regex.Replace(cleaned, @"(\s*-\s*){2,}", " - ");
        cleaned = cleaned.Trim(' ', '-', '.', '_');

        return cleaned.Length == 0 ? "Clip" : cleaned;
    }

    /// <summary>
    /// Whether a character cannot appear in a file name.
    ///
    /// Windows' own set is spelled out rather than taken only from
    /// <see cref="Path.GetInvalidFileNameChars"/>, because that call answers for the machine it
    /// runs on: on Linux it is just NUL and '/', so a name carrying a colon would sail through
    /// the tests and then fail to write on the Windows machine the app actually runs on.
    /// </summary>
    private static bool Forbidden(char c) =>
        c < 32 || WindowsInvalid.Contains(c) || Path.GetInvalidFileNameChars().Contains(c);

    private static readonly char[] WindowsInvalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
}

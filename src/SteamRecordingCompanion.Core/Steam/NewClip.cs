using System.Globalization;
using System.Text.RegularExpressions;

namespace SteamRecordingCompanion.Core.Steam;

/// <summary>
/// The pure part of saving a piece of a clip as a clip of its own, in Steam's layout: where it
/// starts and ends, what it is called, and the two files that describe it. Kept apart from the
/// copying so every number is covered by tests against real files.
///
/// What Steam itself does when you trim a clip, measured on a real one, is the model:
/// it keeps every 3-second chunk the clip touches, byte for byte, renumbered from 1, and
/// records the exact start and length beside them. A chunk keeps its own timestamps, so chunk 1
/// of that clip still decodes from 201.044s. A piece saved here is the same thing with the
/// start on a chunk boundary.
/// </summary>
public static class NewClip
{
    // clip.pb, as measured. Top level: 1 session block, 2 start in session (ms), 3 a time that
    // moves with the start on most clips, 6 bytes in the folder other than clip.pb, 7 Steam's
    // name. Session block: 4 length (ms), 5 video block. Video block: 3 length again.
    private const int SessionBlock = 1;
    private const int StartField = 2;
    private const int StartEpochField = 3;
    private const int FolderBytesField = 6;
    private const int NameField = 7;
    private const int SessionLengthField = 4;
    private const int VideoBlock = 5;
    private const int VideoLengthField = 3;

    /// <summary>
    /// Where a run of chunks sits as a clip, in milliseconds of the video's clock: from the
    /// first chunk's keyframe to the next chunk's, kept inside the original clip so the new one
    /// touches exactly the chunks it holds.
    /// </summary>
    /// <param name="firstStart">Where the first chunk of the run starts, in seconds.</param>
    /// <param name="nextStart">Where the chunk after the run starts; null when the run ends the clip.</param>
    /// <param name="clipStart">The original clip's start, in ms of the video clock.</param>
    /// <param name="clipEnd">The original clip's end, likewise.</param>
    public static (long Start, long Length) Window(double firstStart, double? nextStart, long clipStart, long clipEnd)
    {
        // Rounded inward, so the new clip never reaches a hair into a chunk it does not hold.
        long start = Math.Max(clipStart, (long)Math.Ceiling(firstStart * 1000 - 1e-6));
        long end = nextStart is { } next ? Math.Min(clipEnd, (long)Math.Floor(next * 1000 + 1e-6)) : clipEnd;

        if (end <= start) throw new ArgumentException("The chunks lie outside the clip.");
        return (start, end - start);
    }

    /// <summary>
    /// Steam's names for a clip saved at a moment: the folder is the save time in UTC, the name
    /// the game and the save time in local time - "Counter-Strike 2 - 2026-12-04 6:05:41 PM".
    /// </summary>
    public static (string Folder, string Name) Names(int appId, string game, DateTimeOffset savedAt)
    {
        string folder = string.Create(CultureInfo.InvariantCulture,
            $"clip_{appId}_{savedAt.UtcDateTime:yyyyMMdd_HHmmss}");
        string name = string.Create(CultureInfo.InvariantCulture,
            $"{game} - {savedAt:yyyy-MM-dd h:mm:ss tt}");
        return (folder, name);
    }

    private static readonly Regex DatedName = new(@"^(.+?) - \d{4}-\d{2}-\d{2} ", RegexOptions.CultureInvariant);

    /// <summary>The game part of Steam's name for the original, or the app's name when it has none.</summary>
    public static string GameOf(ClipManifest original) =>
        original.SuggestedName is { } name && DatedName.Match(name) is { Success: true } m
            ? m.Groups[1].Value
            : SteamApps.NameFor(original.AppId);

    /// <summary>
    /// The original clip.pb with the new start, length, size and name, and every other field as
    /// it was. Null when the file does not have the layout this was measured on, in which case
    /// nothing should be written.
    /// </summary>
    public static byte[]? Manifest(
        ReadOnlySpan<byte> original, long startInSession, long length, long folderBytes, string name)
    {
        if (ProtobufMessage.Parse(original) is not { } message) return null;
        if (message.Find(StartField) is not { Wire: WireType.Varint } start) return null;

        long moved = startInSession - (long)start.Value;
        start.Value = (ulong)startInSession;

        if (message.Find(StartEpochField) is { Wire: WireType.Varint } epoch)
        {
            // Rounded the way Steam truncates: on clips where this follows the start it is the
            // session's epoch plus the start, cut to whole seconds.
            epoch.Value = (ulong)Math.Max(0, (long)epoch.Value + (long)Math.Floor(moved / 1000.0));
        }

        bool lengths = message.Edit(SessionBlock, session =>
        {
            session.SetVarint(SessionLengthField, (ulong)length);
            session.Edit(VideoBlock, video => video.SetVarint(VideoLengthField, (ulong)length));
        });
        if (!lengths) return null;

        message.SetVarint(FolderBytesField, (ulong)folderBytes);
        message.SetString(NameField, name);
        return message.ToArray();
    }

    private static readonly Regex PeriodStart = new(@"(<Period\b[^>]*?\bstart="")[^""]*("")", RegexOptions.CultureInvariant);
    private static readonly Regex Duration = new(@"(\bmediaPresentationDuration="")[^""]*("")", RegexOptions.CultureInvariant);

    /// <summary>
    /// The original session.mpd with the new start and length; everything else is Steam's text
    /// as it was. Null when either attribute is missing.
    /// </summary>
    public static string? Mpd(string original, long start, long length)
    {
        if (!PeriodStart.IsMatch(original) || !Duration.IsMatch(original)) return null;

        string text = PeriodStart.Replace(original, m => m.Groups[1].Value + IsoDuration(start) + m.Groups[2].Value, 1);
        return Duration.Replace(text, m => m.Groups[1].Value + IsoDuration(length) + m.Groups[2].Value, 1);
    }

    /// <summary>A length as Steam writes it in session.mpd: PT52.839S, PT3M23.202S, PT37M14.19S.</summary>
    public static string IsoDuration(long milliseconds)
    {
        long hours = milliseconds / 3_600_000;
        long minutes = milliseconds / 60_000 % 60;
        decimal seconds = milliseconds % 60_000 / 1000m;

        string text = "PT";
        if (hours > 0) text += hours.ToString(CultureInfo.InvariantCulture) + "H";
        if (hours > 0 || minutes > 0) text += minutes.ToString(CultureInfo.InvariantCulture) + "M";
        return text + seconds.ToString("0.0##", CultureInfo.InvariantCulture) + "S";
    }
}

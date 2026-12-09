using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Steam;

namespace SteamRecordingCompanion.Core.Highlights;

/// <summary>What sort of clip this is, as far as cutting it goes.</summary>
public enum ClipLength
{
    /// <summary>Trimmed in Steam: shorter than the recording buffer. Someone already chose what to keep.</summary>
    Trimmed,

    /// <summary>Exactly the recording buffer - 120 seconds by default - so never touched in Steam.</summary>
    Unedited,

    /// <summary>Longer than the buffer: a whole match or more, saved from background recording.</summary>
    Long,
}

/// <summary>
/// How one clip is cut, worked out from the clip itself and the run's settings.
///
/// The run panel's minimum kills, intro and outro are written for whole matches: three kills a
/// round and the closing scoreboard make sense across forty minutes and none at all across two.
/// A clip no longer than the buffer is one moment, usually inside one round, so every kill in it
/// counts and there is no scoreboard to show. Pure, so the rules are tested rather than
/// discovered.
/// </summary>
public static class ClipCut
{
    /// <summary>
    /// Steam writes an untouched clip at the buffer length to the millisecond: 120000 on every
    /// sample. Half a second is slack for a buffer setting the app has been told about loosely.
    /// </summary>
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(500);

    public static ClipLength Classify(ClipManifest manifest, TimeSpan buffer)
    {
        TimeSpan gap = manifest.Duration - buffer;
        if (gap.Duration() <= Slack) return ClipLength.Unedited;
        return gap < TimeSpan.Zero ? ClipLength.Trimmed : ClipLength.Long;
    }

    /// <summary>No longer than the buffer: one moment, not a match.</summary>
    public static bool IsShort(ClipLength length) => length != ClipLength.Long;

    /// <summary>
    /// Whether the quiet stretches between fights are cut when the clip itself has not said.
    /// A short clip is one round, kept in one piece; a match reel drops the dead time, as it
    /// always has.
    /// </summary>
    public static bool CutsQuietByDefault(ClipLength length) => !IsShort(length);

    /// <summary>
    /// The mode a clip starts in. A clip trimmed in Steam has had its moment chosen, so it is
    /// kept whole; an unedited one is mostly the footage around the moment, so it starts as its
    /// kills when <paramref name="uneditedStartAsKills"/>; a match follows what was last used.
    /// </summary>
    public static ClipMode StartingMode(ClipLength length, bool uneditedStartAsKills, ClipMode remembered) =>
        length switch
        {
            ClipLength.Trimmed => ClipMode.Whole,
            ClipLength.Unedited when uneditedStartAsKills => ClipMode.Highlights,
            _ => remembered,
        };

    /// <summary>
    /// The options this clip is cut with.
    /// </summary>
    /// <param name="run">The run panel's options, which a long clip takes as they are.</param>
    /// <param name="cutQuietStretches">The clip's own choice, or null for its default.</param>
    public static HighlightWindowOptions For(
        ClipManifest manifest, TimeSpan buffer, HighlightWindowOptions run, bool? cutQuietStretches)
    {
        ClipLength length = Classify(manifest, buffer);
        bool cut = cutQuietStretches ?? CutsQuietByDefault(length);

        HighlightWindowOptions options = run with { KeepRoundsWhole = !cut };

        return IsShort(length)
            ? options with { MinimumKillsPerRound = 1, Intro = TimeSpan.Zero, Outro = TimeSpan.Zero }
            : options;
    }
}

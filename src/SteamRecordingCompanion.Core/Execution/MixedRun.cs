using System.Globalization;
using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Youtube;

namespace SteamRecordingCompanion.Core.Execution;

/// <summary>What one ticked clip is turned into.</summary>
public enum ClipMode
{
    /// <summary>The whole clip, remuxed as recorded.</summary>
    Whole,

    /// <summary>Only the chunks around the kills, as a reel.</summary>
    Highlights,
}

/// <summary>
/// One run that can hold both kinds of clip at once: some cut to highlights, the rest remuxed
/// whole. Each clip carries its own mode, so a whole-map clip can become a reel while a short
/// clip of one moment is kept as it is, in the same press of the button.
///
/// "Join" applies within each kind rather than across them. A reel and an untouched clip are
/// different things, named by different templates, so they are never glued into one video.
/// </summary>
public static class MixedRun
{
    /// <summary>
    /// What the button says it will do, from how many clips of each kind are ticked. Written out
    /// so the button cannot promise one thing and do another: "Make 2 reels, remux 1 clip".
    /// </summary>
    public static string Describe(int highlights, int whole, bool join)
    {
        if (highlights + whole == 0) return "Nothing ticked";

        var parts = new List<string>(2);

        if (highlights > 0)
        {
            parts.Add(join && highlights > 1
                ? $"Join {Count(highlights, "clip")} into one reel"
                : $"Make {Count(highlights, "reel")}");
        }

        if (whole > 0)
        {
            string text = join && whole > 1
                ? $"Join {Count(whole, "clip")} into one video"
                : $"Remux {Count(whole, "clip")}";
            parts.Add(parts.Count == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..]);
        }

        return string.Join(", ", parts);
    }

    private static string Count(int n, string noun) =>
        n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? noun : noun + "s");

    /// <summary>
    /// Runs the reels first, then the whole clips. Reels first because they are the slow part
    /// and the part most likely to be wanted: a run cancelled halfway has done that much.
    /// </summary>
    public static async Task<IReadOnlyList<ClipOutcome>> RunAsync(
        ClipBatchService batch,
        IReadOnlyList<ClipListing> highlights,
        IReadOnlyList<ClipListing> whole,
        bool join,
        AppSettings settings,
        ProcessedClipLog processed,
        HighlightWindowOptions windowOptions,
        IYouTubeUploader? youtube = null,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default,
        Func<ClipListing, HighlightWindowOptions>? optionsFor = null,
        Func<ClipListing, ClipEdit>? editFor = null)
    {
        var outcomes = new List<ClipOutcome>();

        if (highlights.Count > 0)
        {
            outcomes.AddRange(await batch
                .RunHighlightsAsync(highlights, settings, processed, windowOptions, join, youtube, progress, ct, optionsFor, editFor)
                .ConfigureAwait(false));
        }

        // Whole clips with sections marked by hand are cut by chunks, as reels are. Joined with
        // plain whole clips, every one of them goes that way, so the join is one video; a plain
        // clip cut by chunks keeps all of its chunks, which is up to three seconds more either
        // side than Steam's own trim.
        bool Edited(ClipListing l) => editFor?.Invoke(l).HasSections == true;
        List<ClipListing> byHand = whole.Where(Edited).ToList();

        if (byHand.Count > 0)
        {
            List<ClipListing> cut = join ? whole.ToList() : byHand;
            outcomes.AddRange(await batch
                .RunHighlightsAsync(cut, settings, processed, windowOptions, join, youtube, progress, ct,
                    optionsFor, editFor, wholeClips: true)
                .ConfigureAwait(false));
            whole = whole.Except(cut).ToList();
        }

        if (whole.Count > 0)
        {
            // Joining one clip is just remuxing it, and the stitch path would refuse it.
            outcomes.AddRange(join && whole.Count > 1
                ? await batch.RunStitchAsync(whole, settings, processed, youtube, progress, ct).ConfigureAwait(false)
                : await batch.RunAsync(whole, settings, processed, youtube, progress, ct).ConfigureAwait(false));
        }

        return outcomes;
    }
}

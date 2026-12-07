using SteamClipRemuxer.Core.Configuration;
using SteamClipRemuxer.Core.Execution;
using SteamClipRemuxer.Core.Steam;
using SteamClipRemuxer.Core.Timelines;

namespace SteamClipRemuxer.Core.Highlights;

/// <summary>A stretch of the footage, in seconds from where the footage starts.</summary>
public readonly record struct PreviewSpan(double Start, double End)
{
    public double Length => End - Start;
}

/// <summary>A fight, and whether the reel keeps it with the options as they stand.</summary>
public sealed record PreviewFight(PreviewSpan Span, int Kills, bool Kept);

/// <summary>A run of chunks the reel would keep, with the chunk numbers it covers (from 1, inclusive).</summary>
public sealed record PreviewRun(PreviewSpan Span, RunKind Kind, int FirstChunk = 0, int LastChunk = 0);

/// <summary>
/// What a highlights run would keep of one clip, worked out without touching FFmpeg so it can be
/// redrawn every time a box on the main window changes.
///
/// An estimate, and labelled as one where it is shown. The real cut reads where Steam put its
/// keyframes, which takes assembling the clip; this assumes the three-second chunks Steam writes,
/// which the measured gaps (2.999 and 3.001) say is right to within a frame. The planning itself
/// is the real thing: the same <see cref="ChunkWindows.Plan"/> the cut calls, fed the same
/// fights, so the preview cannot disagree with the run about which fights survive.
/// </summary>
public sealed record HighlightPreview
{
    /// <summary>Steam's chunk length, assumed here and read for real by the cut.</summary>
    public const double ChunkSeconds = 3.0;

    /// <summary>How long the footage is, chunk-rounded.</summary>
    public required double Length { get; init; }

    /// <summary>Where a match is on: everything outside is warmup or menus.</summary>
    public required IReadOnlyList<PreviewSpan> Matches { get; init; }

    public required IReadOnlyList<PreviewFight> Fights { get; init; }

    /// <summary>What is kept, after any sections marked or dropped by hand.</summary>
    public required IReadOnlyList<PreviewRun> Runs { get; init; }

    /// <summary>What the automatic cut alone would keep, so a dropped fight can be shown and brought back.</summary>
    public IReadOnlyList<PreviewRun> AutomaticRuns { get; init; } = Array.Empty<PreviewRun>();

    /// <summary>How many chunks the footage is.</summary>
    public int ChunkCount { get; init; }

    /// <summary>The chunk covering a moment, in seconds from the start of the footage, numbered from 1.</summary>
    public int ChunkAt(double seconds) =>
        Math.Clamp((int)Math.Floor(seconds / ChunkSeconds) + 1, 1, Math.Max(1, ChunkCount));

    /// <summary>A chunk's span, in seconds from the start of the footage.</summary>
    public PreviewSpan SpanOf(int first, int last) =>
        new((first - 1) * ChunkSeconds, Math.Min(Length, last * ChunkSeconds));

    public double KeptSeconds => Runs.Sum(r => r.Span.Length);

    public int KeptFights => Fights.Count(f => f.Kept);

    /// <summary>
    /// Reads the clip's timeline and counts its chunks. Null when there is no timeline to read,
    /// which is the case the main window already explains in words.
    /// </summary>
    public static HighlightPreview? For(
        ClipFolder clip, HighlightWindowOptions options, ClipMode mode = ClipMode.Highlights, ClipEdit? edit = null)
    {
        if (clip.TimelinePath is null) return null;

        SessionTimeline timeline;
        try
        {
            timeline = SessionTimeline.Load(clip.TimelinePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or System.Text.Json.JsonException)
        {
            return null;
        }

        int chunks;
        try
        {
            chunks = DashSegments.Chunks(clip.VideoPath, DashSegments.VideoStream).Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return Build(timeline, clip.Manifest, chunks, options, mode, edit);
    }

    /// <summary>The pure part, split out so it is tested without a clip folder.</summary>
    public static HighlightPreview Build(
        SessionTimeline timeline,
        ClipManifest manifest,
        int chunkCount,
        HighlightWindowOptions options,
        ClipMode mode = ClipMode.Highlights,
        ClipEdit? edit = null)
    {
        double offset = manifest.VideoSessionOffset.TotalSeconds;

        // The chunks start at the keyframe at or before the clip, on Steam's three-second grid
        // in the video session's clock.
        double clipStart = (manifest.StartInSession - manifest.VideoSessionOffset).TotalSeconds;
        double first = Math.Floor(clipStart / ChunkSeconds) * ChunkSeconds;

        if (chunkCount <= 0)
            chunkCount = Math.Max(1, (int)Math.Ceiling(manifest.Duration.TotalSeconds / ChunkSeconds));

        var chunkStarts = Enumerable.Range(0, chunkCount).Select(i => first + (i * ChunkSeconds)).ToList();
        double streamEnd = first + (chunkCount * ChunkSeconds);

        // Footage-relative from here on: 0 is the first chunk, in the timeline's clock.
        double zero = first + offset;
        var spanStart = TimeSpan.FromSeconds(zero);
        var spanEnd = TimeSpan.FromSeconds(streamEnd + offset);
        double length = streamEnd - first;

        IReadOnlyList<Engagement> fights = HighlightSelector.Engagements(
            timeline, spanStart, spanEnd, options.IncludeWarmup);

        IReadOnlyList<RoundStart> roundStarts = timeline.RoundStarts();
        IReadOnlyList<ChunkRun> automatic = ChunkWindows.Plan(
            chunkStarts, streamEnd, offset, fights,
            roundStarts,
            options.StopBeforeDeaths
                ? HighlightSelector.Deaths(timeline, spanStart, spanEnd)
                : Array.Empty<TimeSpan>(),
            options);

        // A whole clip with nothing marked is kept entire, as one run; otherwise the edits decide.
        edit ??= new ClipEdit();
        IReadOnlyList<ChunkRun> runs = mode == ClipMode.Whole && !edit.HasSections
            ? new[] { new ChunkRun { FirstIndex = 1, LastIndex = chunkCount, Kind = RunKind.Manual, Engagements = fights } }
            : ClipSections.Apply(automatic, mode, edit, chunkStarts, streamEnd, offset, fights, roundStarts);

        var kept = runs.SelectMany(r => r.Engagements).ToHashSet();

        PreviewRun ToPreview(ChunkRun r) => new(
            new PreviewSpan((r.FirstIndex - 1) * ChunkSeconds, Math.Min(length, r.LastIndex * ChunkSeconds)),
            r.Kind, r.FirstIndex, r.LastIndex);

        return new HighlightPreview
        {
            Length = length,
            Matches = timeline.Entries
                .Where(e => e.Type == "phase")
                .Select(e => new PreviewSpan(
                    e.Time.TotalSeconds - zero,
                    // A phase written with no duration is still going.
                    e.Duration > TimeSpan.Zero ? e.End.TotalSeconds - zero : length))
                .Select(s => new PreviewSpan(Math.Max(0, s.Start), Math.Min(length, s.End)))
                .Where(s => s.End > s.Start)
                .ToList(),
            Fights = fights
                .Select(f => new PreviewFight(
                    new PreviewSpan(f.FirstKill.TotalSeconds - zero, f.LastKill.TotalSeconds - zero),
                    f.KillCount,
                    kept.Contains(f)))
                .ToList(),
            Runs = runs.Select(ToPreview).ToList(),
            AutomaticRuns = automatic.Select(ToPreview).ToList(),
            ChunkCount = chunkCount,
        };
    }
}

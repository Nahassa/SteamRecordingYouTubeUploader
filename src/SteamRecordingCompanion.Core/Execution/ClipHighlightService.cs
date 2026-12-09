using System.Globalization;
using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Highlights;
using SteamRecordingCompanion.Core.Planning;
using SteamRecordingCompanion.Core.Probing;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Timelines;

namespace SteamRecordingCompanion.Core.Execution;

/// <summary>What was found in one clip, and the pieces cut out of it.</summary>
public sealed record ClipHighlightResult
{
    /// <summary>The cut pieces, oldest first, ready to be joined. Empty when nothing qualified.</summary>
    public required IReadOnlyList<StitchInput> Parts { get; init; }

    public required IReadOnlyList<ChunkRun> Runs { get; init; }

    /// <summary>Why there is nothing to show, when there is nothing to show.</summary>
    public string? Nothing { get; init; }
}

/// <summary>
/// Cuts a Steam clip down to the fights in it, without re-encoding anything.
///
/// The cut works in whole chunks because that is the only unit a copy can cut in: Steam writes a
/// keyframe at the start of every chunk and nowhere else, so three seconds is the finest possible
/// grain and a chunk can be kept or dropped whole. Selecting chunks is a byte copy, and what
/// comes out is the same bitstream Steam recorded.
///
/// Kill times come from the clip's own timeline, in milliseconds. No video is analysed, so a kill
/// Steam did not record is a kill this cannot find.
/// </summary>
public sealed class ClipHighlightService
{
    private readonly IProcessRunner _runner;
    private readonly IMediaProbe _probe;
    private readonly IVideoStreamHasher _hasher;
    private readonly IPipelineLog _log;
    private readonly string _ffmpegPath;
    private readonly string _ffprobePath;

    /// <summary>Steam writes video as 0 and audio as 1; a separate microphone track would follow.</summary>
    private const int MaxStreams = 8;

    public ClipHighlightService(
        IProcessRunner runner,
        IMediaProbe probe,
        IVideoStreamHasher hasher,
        IPipelineLog? log = null,
        string ffmpegPath = "ffmpeg",
        string ffprobePath = "ffprobe")
    {
        _runner = runner;
        _probe = probe;
        _hasher = hasher;
        _log = log ?? NullPipelineLog.Instance;
        _ffmpegPath = ffmpegPath;
        _ffprobePath = ffprobePath;
    }

    /// <summary>
    /// Asks ffprobe only for keyframes, which is what makes reading the chunk boundaries cheap:
    /// 0.2 seconds on the sample, because nothing else is decoded.
    /// </summary>
    public static IReadOnlyList<string> BuildKeyframeArguments(string filePath) => new[]
    {
        "-v", "error",
        "-select_streams", "v:0",
        "-skip_frame", "nokey",
        "-show_entries", "frame=pts_time",
        "-of", "csv=p=0",
        "-i", filePath,
    };

    /// <summary>
    /// Reads the keyframe times out of ffprobe's output. Pure, so the parsing is tested rather
    /// than discovered during a run.
    /// </summary>
    public static IReadOnlyList<double> ParseKeyframes(string probeOutput)
    {
        var times = new List<double>();

        foreach (string raw in probeOutput.Split('\n'))
        {
            string line = raw.Trim().TrimEnd(',');
            if (line.Length == 0) continue;

            if (double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out double t))
                times.Add(t);
        }

        times.Sort();
        return times;
    }

    public async Task<ClipHighlightResult> CutAsync(
        ClipFolder clip,
        string workspace,
        RemuxOptions options,
        HighlightWindowOptions windowOptions,
        IProgress<(int Completed, int Total)>? cuts = null,
        CancellationToken ct = default,
        ClipMode mode = ClipMode.Highlights,
        ClipEdit? edit = null)
    {
        Directory.CreateDirectory(workspace);
        edit ??= new ClipEdit();

        // A whole clip cut by chunks - to its marked sections, or whole for a join - needs no
        // kills, so it needs no timeline; one that has a timeline still uses it, to name the pieces.
        bool byHand = mode == ClipMode.Whole;

        SessionTimeline? timeline = null;
        if (clip.TimelinePath is null)
        {
            if (!byHand) return Empty("the clip has no timeline, so its kills cannot be located");
        }
        else
        {
            try
            {
                timeline = SessionTimeline.Load(clip.TimelinePath);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
            {
                if (!byHand) return Empty($"the timeline could not be read ({ex.Message})");
            }
        }

        // Assembled once, to read where Steam put its keyframes. Those are the chunk boundaries,
        // read rather than assumed to be 3.0s apart: the measured gaps are 2.999 and 3.001.
        string whole = await DashSegments
            .AssembleAsync(clip.VideoPath, DashSegments.VideoStream, Path.Combine(workspace, "whole.mp4"), ct)
            .ConfigureAwait(false);

        SourceMedia source = await _probe.ProbeAsync(whole, ct).ConfigureAwait(false);
        IReadOnlyList<double> chunkStarts = await ReadKeyframesAsync(whole, ct).ConfigureAwait(false);

        if (chunkStarts.Count == 0)
            return Empty("no keyframes were found in the clip's video");

        double streamEnd = EndOf(chunkStarts, source.DurationSeconds);

        // The chunks reach a little either side of the clip itself, because the first one starts
        // at the keyframe before it. Search that span rather than the clip's own, so a kill in
        // the pre-roll is not missed.
        double offset = clip.Manifest.VideoSessionOffset.TotalSeconds;
        var spanStart = TimeSpan.FromSeconds(chunkStarts[0] + offset);
        var spanEnd = TimeSpan.FromSeconds(streamEnd + offset);

        IReadOnlyList<Engagement> fights = timeline is null
            ? Array.Empty<Engagement>()
            : HighlightSelector.Engagements(timeline, spanStart, spanEnd, windowOptions.IncludeWarmup);
        IReadOnlyList<RoundStart> roundStarts = timeline?.RoundStarts() ?? Array.Empty<RoundStart>();

        // Hand-marked sections can keep footage with no kill in it, so no kills is only the end of
        // the road when nothing was marked.
        if (fights.Count == 0 && !byHand && !edit.HasSections) return Empty("the timeline records no kills in this clip");

        IReadOnlyList<ChunkRun> automatic = timeline is null || fights.Count == 0
            ? Array.Empty<ChunkRun>()
            : ChunkWindows.Plan(
                chunkStarts, streamEnd, offset, fights,
                roundStarts,
                windowOptions.StopBeforeDeaths
                    ? HighlightSelector.Deaths(timeline, spanStart, spanEnd)
                    : Array.Empty<TimeSpan>(),
                windowOptions);

        IReadOnlyList<ChunkRun> runs = ClipSections.Apply(
            automatic, mode, edit, chunkStarts, streamEnd, offset, fights, roundStarts);

        if (runs.Count == 0)
        {
            return Empty(edit.HasSections
                ? "every section was dropped"
                : $"no round in this clip reached {windowOptions.MinimumKillsPerRound} kills");
        }

        if (edit.HasSections)
            _log.Info($"  cut by hand: {runs.Count} piece(s) from the sections marked");

        // A round cut into two pieces is still one round, so both pieces carry the round's own
        // label and share a chapter. Built here rather than in CutRunAsync because naming a round
        // needs every run of it, and a run only knows itself.
        Dictionary<string, string> roundLabels = runs
            .Where(r => r.ChapterGroup is not null)
            .GroupBy(r => r.ChapterGroup!, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => ChunkWindows.RoundLabel(g.ToList()),
                StringComparer.Ordinal);

        // The whole set is known before the first chunk is touched - Plan is pure, so by here the
        // number of cuts to come is exact rather than estimated, and the caller can show a real
        // position instead of a spinner.
        var parts = new List<StitchInput>();
        for (int i = 0; i < runs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            cuts?.Report((i, runs.Count));

            parts.Add(await CutRunAsync(
                    clip, runs[i], i, source, workspace, options, roundLabels, ct)
                .ConfigureAwait(false));
        }

        cuts?.Report((runs.Count, runs.Count));

        return new ClipHighlightResult { Parts = parts, Runs = runs };
    }

    /// <summary>
    /// Writes one run of chunks out as a playable file, the same way a reel's piece is cut: a byte
    /// copy, verified against the source. For previewing a section before running anything.
    /// </summary>
    public async Task<string> CutSectionAsync(
        ClipFolder clip, ChunkSpan span, string outputPath, RemuxOptions options, CancellationToken ct = default)
    {
        string workspace = Path.Combine(Path.GetTempPath(), "sclip-section-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            string video = await DashSegments
                .AssembleRangeAsync(clip.VideoPath, DashSegments.VideoStream, span.First, span.Last,
                    Path.Combine(workspace, "probe.mp4"), ct)
                .ConfigureAwait(false);
            SourceMedia source = await _probe.ProbeAsync(video, ct).ConfigureAwait(false);

            var run = new ChunkRun
            {
                FirstIndex = span.First, LastIndex = span.Last, Kind = RunKind.Manual,
                Engagements = Array.Empty<Engagement>(),
            };

            StitchInput part = await CutRunAsync(
                    clip, run, 0, source, workspace, options, new Dictionary<string, string>(), ct)
                .ConfigureAwait(false);

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.Move(part.Path, outputPath, overwrite: true);
            return outputPath;
        }
        finally
        {
            try { Directory.Delete(workspace, recursive: true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Byte-copies one run of chunks out of Steam's folder and muxes it into a part.</summary>
    private async Task<StitchInput> CutRunAsync(
        ClipFolder clip,
        ChunkRun run,
        int index,
        SourceMedia source,
        string workspace,
        RemuxOptions options,
        IReadOnlyDictionary<string, string> roundLabels,
        CancellationToken ct)
    {
        var assembled = new List<string>();

        for (int stream = 0; stream < MaxStreams; stream++)
        {
            if (!DashSegments.HasStream(clip.VideoPath, stream)) continue;

            assembled.Add(await DashSegments.AssembleRangeAsync(
                    clip.VideoPath, stream, run.FirstIndex, run.LastIndex,
                    Path.Combine(workspace, $"run{index:00}-stream{stream}.mp4"), ct)
                .ConfigureAwait(false));
        }

        if (assembled.Count == 0)
            throw new InvalidOperationException("The clip has no readable video segments.");

        string partPath = Path.Combine(workspace, $"run{index:00}.mp4");

        // No trim: the run is already exactly the chunks wanted, and asking FFmpeg to seek is
        // what hides unwanted footage behind an edit list the concat demuxer then discards.
        IReadOnlyList<string> args = ClipRemuxService.BuildArguments(
            source, assembled, partPath, options, trimStart: null, trimDuration: null);

        string before = await _hasher.HashAsync(assembled[0], ct).ConfigureAwait(false);

        ProcessResult result = await _runner.RunAsync(_ffmpegPath, args, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"FFmpeg failed ({result.ExitCode}): {Tail(result.StandardError)}");
        }

        if (!File.Exists(partPath) || new FileInfo(partPath).Length == 0)
            throw new InvalidOperationException("FFmpeg reported success but wrote no output.");

        string after = await _hasher.HashAsync(partPath, ct).ConfigureAwait(false);
        if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
        {
            throw new IntegrityCheckException(
                $"The video stream changed while cutting {run.Label}, so the output was discarded.");
        }

        // The log stays per-run, naming the fight actually cut here; the chapter is the round's.
        _log.Info(
            $"  {run.Label}: chunks {run.FirstIndex}-{run.LastIndex} ({run.ChunkCount} x ~3s), video copied");

        string label = run.ChapterGroup is { } group && roundLabels.TryGetValue(group, out string? round)
            ? round
            : run.Label;

        return new StitchInput(partPath, label, run.ChapterGroup, IsFight: run.Kind == RunKind.Fight);
    }

    private async Task<IReadOnlyList<double>> ReadKeyframesAsync(string filePath, CancellationToken ct)
    {
        ProcessResult result = await _runner
            .RunAsync(_ffprobePath, BuildKeyframeArguments(filePath), ct)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not read the clip's keyframes: {Tail(result.StandardError)}");
        }

        return ParseKeyframes(result.StandardOutput);
    }

    /// <summary>
    /// Where the last chunk ends. ffprobe reports the format duration of these assembled streams
    /// as the end timestamp rather than a length, because they keep the session's clock, so it is
    /// only trusted when it lands past the last keyframe.
    /// </summary>
    public static double EndOf(IReadOnlyList<double> chunkStarts, double reportedDuration)
    {
        double last = chunkStarts[^1];
        if (reportedDuration > last) return reportedDuration;

        double gap = chunkStarts.Count > 1
            ? chunkStarts.Zip(chunkStarts.Skip(1), (a, b) => b - a).Max()
            : 3;

        return last + gap;
    }

    private static ClipHighlightResult Empty(string why) => new()
    {
        Parts = Array.Empty<StitchInput>(),
        Runs = Array.Empty<ChunkRun>(),
        Nothing = why,
    };

    private static string Tail(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? "no output" : lines[^1].Trim();
    }
}

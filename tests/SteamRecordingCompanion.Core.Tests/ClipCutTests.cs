using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Highlights;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Timelines;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

public class ClipCutTests
{
    private static readonly TimeSpan Buffer = TimeSpan.FromSeconds(120);

    private static ClipManifest Clip(double seconds) => new()
    {
        TimelineFile = "timeline_x",
        SessionStart = DateTimeOffset.UnixEpoch,
        StartInSession = TimeSpan.Zero,
        Duration = TimeSpan.FromSeconds(seconds),
    };

    private static readonly HighlightWindowOptions MatchOptions = new()
    {
        MinimumKillsPerRound = 3,
        Intro = TimeSpan.FromSeconds(6),
        Outro = TimeSpan.FromSeconds(9),
        StopBeforeDeaths = true,
    };

    [Theory]
    [InlineData(52.839, ClipLength.Trimmed)]
    [InlineData(119.4, ClipLength.Trimmed)]
    [InlineData(120.0, ClipLength.Unedited)]
    [InlineData(120.3, ClipLength.Unedited)]
    [InlineData(2292, ClipLength.Long)]
    public void A_clip_is_trimmed_unedited_or_long_against_the_buffer(double seconds, ClipLength expected) =>
        Assert.Equal(expected, ClipCut.Classify(Clip(seconds), Buffer));

    [Theory]
    [InlineData(52.839)]
    [InlineData(120.0)]
    public void A_short_clip_counts_every_kill_and_has_no_intro_or_outro(double seconds)
    {
        // The run panel's three kills a round and closing scoreboard are for a whole match.
        HighlightWindowOptions options = ClipCut.For(Clip(seconds), Buffer, MatchOptions, cutQuietStretches: null);

        Assert.Equal(1, options.MinimumKillsPerRound);
        Assert.Equal(TimeSpan.Zero, options.Intro);
        Assert.Equal(TimeSpan.Zero, options.Outro);
        Assert.True(options.StopBeforeDeaths);
        Assert.True(options.KeepRoundsWhole);
    }

    [Fact]
    public void A_match_takes_the_run_options_as_they_are_and_cuts_the_quiet_stretches()
    {
        HighlightWindowOptions options = ClipCut.For(Clip(2292), Buffer, MatchOptions, cutQuietStretches: null);

        Assert.Equal(MatchOptions with { KeepRoundsWhole = false }, options);
    }

    [Theory]
    [InlineData(52.839, true)]
    [InlineData(52.839, false)]
    [InlineData(2292, true)]
    [InlineData(2292, false)]
    public void The_clips_own_choice_beats_its_default(double seconds, bool cut)
    {
        HighlightWindowOptions options = ClipCut.For(Clip(seconds), Buffer, MatchOptions, cut);
        Assert.Equal(!cut, options.KeepRoundsWhole);
    }

    [Theory]
    [InlineData(ClipLength.Trimmed, true, ClipMode.Highlights, ClipMode.Whole)]
    [InlineData(ClipLength.Unedited, true, ClipMode.Whole, ClipMode.Highlights)]
    [InlineData(ClipLength.Unedited, false, ClipMode.Whole, ClipMode.Whole)]
    [InlineData(ClipLength.Long, true, ClipMode.Whole, ClipMode.Whole)]
    [InlineData(ClipLength.Long, true, ClipMode.Highlights, ClipMode.Highlights)]
    public void Each_kind_of_clip_starts_in_its_own_mode(
        ClipLength length, bool uneditedAsKills, ClipMode remembered, ClipMode expected) =>
        Assert.Equal(expected, ClipCut.StartingMode(length, uneditedAsKills, remembered));

    [Fact]
    public void Edits_survive_a_round_trip_and_an_empty_edit_is_not_stored()
    {
        string path = Path.Combine(Path.GetTempPath(), "sclip-edits-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var edits = new ClipEdits();
            edits.Set("a", new ClipEdit { CutQuietStretches = true });
            edits.Set("b", new ClipEdit { CutQuietStretches = false });
            edits.Set("c", new ClipEdit());
            edits.Save(path);

            ClipEdits loaded = ClipEdits.Load(path);
            Assert.Equal(2, loaded.Count);
            Assert.True(loaded.For("a").CutQuietStretches);
            Assert.False(loaded.For("b").CutQuietStretches);
            Assert.Null(loaded.For("c").CutQuietStretches);

            loaded.Set("a", new ClipEdit());
            Assert.Equal(1, loaded.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

/// <summary>
/// A real clip, trimmed in Steam: a pistol-round ace on Dust II, 52.839 seconds over 19 chunks.
/// The fixture keeps everything but the video - clip.pb, session.mpd, the timeline with the other
/// players renamed, and the two initialisation segments - and the test writes one-byte stand-ins
/// for the chunks, which is all counting them needs.
/// </summary>
public sealed class RealTrimmedClipTests : IDisposable
{
    private const string Name = "clip_730_20261204_170544";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sclip-real-" + Guid.NewGuid().ToString("N"));

    public RealTrimmedClipTests()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", Name);
        string target = Path.Combine(_root, "clips", Name);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        string video = Path.Combine(target, "video", "bg_730_20261204_153950");
        for (int i = 1; i <= 19; i++)
        {
            File.WriteAllBytes(Path.Combine(video, $"chunk-stream0-{i:00000}.m4s"), new byte[] { 0 });
            File.WriteAllBytes(Path.Combine(video, $"chunk-stream1-{i:00000}.m4s"), new byte[] { 0 });
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private ClipFolder Clip() => Assert.Single(ClipFolder.Discover(_root));

    [Fact]
    public void Reads_where_steam_put_the_clip()
    {
        ClipManifest m = Clip().Manifest;

        Assert.Equal(TimeSpan.FromMilliseconds(229143), m.StartInSession);
        Assert.Equal(TimeSpan.FromMilliseconds(52839), m.Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(25941), m.VideoSessionOffset);
        Assert.Equal(730, m.AppId);
        Assert.Equal(ClipLength.Trimmed, ClipCut.Classify(m, TimeSpan.FromSeconds(120)));
    }

    [Fact]
    public void By_default_the_ace_is_kept_as_one_piece()
    {
        ClipFolder clip = Clip();
        HighlightWindowOptions options = ClipCut.For(clip.Manifest, TimeSpan.FromSeconds(120), new HighlightWindowOptions(), null);

        HighlightPreview preview = HighlightPreview.For(clip, options)!;

        Assert.Equal(5, preview.Fights.Sum(f => f.Kills));
        PreviewRun run = Assert.Single(preview.Runs);
        Assert.Equal(3, run.Span.Start, 3);
        Assert.Equal(54, run.Span.End, 3);
    }

    [Fact]
    public void Cutting_the_quiet_stretches_drops_the_nine_seconds_between_the_third_and_fourth_kill()
    {
        ClipFolder clip = Clip();
        HighlightWindowOptions options = ClipCut.For(clip.Manifest, TimeSpan.FromSeconds(120), new HighlightWindowOptions(), true);

        HighlightPreview preview = HighlightPreview.For(clip, options)!;

        Assert.Equal(new[] { (3.0, 27.0), (36.0, 54.0) },
            preview.Runs.Select(r => (Math.Round(r.Span.Start, 3), Math.Round(r.Span.End, 3))).ToArray());
    }

    [Fact]
    public void Dropping_a_fight_and_marking_the_last_chunk_shows_in_the_preview()
    {
        ClipFolder clip = Clip();
        HighlightWindowOptions options = ClipCut.For(clip.Manifest, TimeSpan.FromSeconds(120), new HighlightWindowOptions(), true);

        // The second piece is chunks 13-18 (36-54s); drop 13-15, which holds the fight at 39s,
        // and add the last chunk.
        var edit = new Configuration.ClipEdit
        {
            Removed = new[] { new Configuration.ChunkSpan(13, 15) },
            Added = new[] { new Configuration.ChunkSpan(19, 19) },
        };

        HighlightPreview preview = HighlightPreview.For(clip, options, Execution.ClipMode.Highlights, edit)!;

        Assert.Equal(new[] { (2, 9), (16, 19) }, preview.Runs.Select(r => (r.FirstChunk, r.LastChunk)).ToArray());
        Assert.Equal(new[] { (2, 9), (13, 18) }, preview.AutomaticRuns.Select(r => (r.FirstChunk, r.LastChunk)).ToArray());
        Assert.Equal(3, preview.KeptFights);
        Assert.Equal(19, preview.ChunkCount);
    }

    [Fact]
    public void A_whole_clip_with_nothing_marked_previews_as_all_of_it()
    {
        ClipFolder clip = Clip();
        HighlightPreview preview = HighlightPreview.For(clip, new HighlightWindowOptions(), Execution.ClipMode.Whole)!;

        PreviewRun run = Assert.Single(preview.Runs);
        Assert.Equal((1, 19), (run.FirstChunk, run.LastChunk));
        Assert.Equal(preview.Fights.Count, preview.KeptFights);
    }
}

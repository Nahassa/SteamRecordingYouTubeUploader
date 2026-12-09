using SteamRecordingCompanion.Core.Highlights;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Timelines;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

/// <summary>
/// A match left to the menu and rejoined. Steam closes the phase on leaving and opens no new one
/// on return, so the rest of the match has rounds but no phase. That used to read as warmup.
/// </summary>
public sealed class RejoinedMatchTests
{
    private static TimelineEntry Phase(double at, double length) => new()
    {
        Time = TimeSpan.FromSeconds(at), Duration = TimeSpan.FromSeconds(length), Type = "phase",
        Tags = new Dictionary<string, string> { ["Map"] = "Mirage", ["Mode"] = "Competitive" },
    };

    private static TimelineEntry Round(double at, int n) => new()
    {
        Time = TimeSpan.FromSeconds(at), Type = "event", Title = $"Start of round {n}",
    };

    private static TimelineEntry GameMode(double at, int mode) => new()
    {
        Time = TimeSpan.FromSeconds(at), Type = "gamemode", Mode = mode,
    };

    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>The shape of the measured session, in round numbers.</summary>
    private static SessionTimeline Rejoined() => new(new[]
    {
        GameMode(0, 1),
        Phase(100, 270), Round(105, 1), Round(190, 2), Round(280, 3), Round(365, 4),
        GameMode(370, 3), GameMode(376, 4), GameMode(380, 1),
        Round(386, 4), Round(530, 5), Round(615, 6),
        GameMode(2000, 3),
    });

    [Fact]
    public void Rounds_played_after_rejoining_are_in_the_match()
    {
        SessionTimeline timeline = Rejoined();

        Assert.True(timeline.InMatch(S(400)));
        Assert.True(timeline.InMatch(S(1500)));
    }

    [Fact]
    public void The_menu_and_loading_between_leaving_and_the_restarted_round_are_not()
    {
        SessionTimeline timeline = Rejoined();

        Assert.False(timeline.InMatch(S(375)));
        Assert.False(timeline.InMatch(S(383)));
    }

    [Fact]
    public void The_resumed_match_ends_when_the_game_next_leaves_play()
    {
        SessionTimeline timeline = Rejoined();

        Assert.Equal(new[] { new MatchSpan(S(100), S(370)), new MatchSpan(S(386), S(2000)) }, timeline.MatchSpans());
        Assert.False(timeline.InMatch(S(2100)));
    }

    [Fact]
    public void Warmup_before_the_next_match_stays_out_though_the_last_match_had_rounds()
    {
        var timeline = new SessionTimeline(new[]
        {
            Phase(100, 900), Round(105, 1), Round(900, 23), GameMode(1000, 3),
            GameMode(1300, 1),                        // warmup of the next map: no rounds
            Phase(1400, 600), Round(1405, 1),
        });

        Assert.False(timeline.InMatch(S(1350)));
        Assert.Equal(2, timeline.MatchSpans().Count);
    }

    [Fact]
    public void A_session_with_no_phases_still_counts_everything()
    {
        var timeline = new SessionTimeline(new[] { Round(10, 1), GameMode(50, 3) });

        Assert.Empty(timeline.MatchSpans());
        Assert.True(timeline.InMatch(S(100)));
    }
}

/// <summary>
/// A real whole-map clip of a Mirage match that was left and rejoined in round 4 (other players
/// renamed Bot1-Bot16). Before the fix only round 1-3 kills were found, and neither 3k.
/// </summary>
public sealed class RealRejoinedClipTests : IDisposable
{
    private const string Name = "clip_730_20261207_211904";
    private static readonly TimeSpan Buffer = TimeSpan.FromSeconds(120);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sclip-rejoin-" + Guid.NewGuid().ToString("N"));

    public RealRejoinedClipTests()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", Name);
        string target = Path.Combine(_root, "clips", Name);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        // 37:14.19 of footage is 745 three-second chunks.
        string video = Path.Combine(target, "video", "bg_730_20261207_194837");
        for (int i = 1; i <= 745; i++)
        {
            File.WriteAllBytes(Path.Combine(video, $"chunk-stream0-{i:00000}.m4s"), new byte[] { 0 });
            File.WriteAllBytes(Path.Combine(video, $"chunk-stream1-{i:00000}.m4s"), new byte[] { 0 });
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private HighlightPreview Preview(int minKills, bool cutQuiet)
    {
        ClipFolder clip = Assert.Single(ClipFolder.Discover(_root));
        Assert.Equal(ClipLength.Long, ClipCut.Classify(clip.Manifest, Buffer));
        HighlightWindowOptions options = ClipCut.For(
            clip.Manifest, Buffer, new HighlightWindowOptions { MinimumKillsPerRound = minKills }, cutQuiet);
        return HighlightPreview.For(clip, options)!;
    }

    [Fact]
    public void Every_kill_of_the_match_is_found_including_after_the_rejoin()
    {
        HighlightPreview preview = Preview(1, cutQuiet: true);

        Assert.Equal(15, preview.Fights.Sum(f => f.Kills));
        Assert.Contains(preview.Fights, f => f.Span.Start > 1900);
    }

    [Fact]
    public void Both_triple_kill_rounds_make_a_three_kill_reel()
    {
        HighlightPreview preview = Preview(3, cutQuiet: false);

        Assert.Equal(new[] { (320, 327), (493, 524) }, preview.Runs.Select(r => (r.FirstChunk, r.LastChunk)));
    }

    [Fact]
    public void The_match_band_covers_the_rejoined_rounds()
    {
        HighlightPreview preview = Preview(1, cutQuiet: true);

        Assert.Equal(2, preview.Matches.Count);
        Assert.True(preview.Matches[1].End > 2200, "the resumed match runs to the end of the clip");
    }
}

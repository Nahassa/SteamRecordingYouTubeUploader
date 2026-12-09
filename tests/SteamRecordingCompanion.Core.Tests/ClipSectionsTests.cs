using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Highlights;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Timelines;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

public class ClipSectionsTests
{
    /// <summary>Ten three-second chunks; the timeline clock equals the video clock (no offset).</summary>
    private static readonly double[] Chunks = Enumerable.Range(0, 10).Select(i => i * 3.0).ToArray();
    private const double End = 30;

    private static Engagement Fight(double at, int? round = null) => new()
    {
        FirstKill = TimeSpan.FromSeconds(at), LastKill = TimeSpan.FromSeconds(at), KillCount = 1, Round = round,
    };

    private static ChunkRun Run(int first, int last, RunKind kind = RunKind.Fight, params Engagement[] fights) => new()
    {
        FirstIndex = first, LastIndex = last, Kind = kind, Engagements = fights,
    };

    private static (int, int)[] Spans(IEnumerable<ChunkRun> runs) => runs.Select(r => (r.FirstIndex, r.LastIndex)).ToArray();

    private static IReadOnlyList<ChunkRun> Apply(
        IReadOnlyList<ChunkRun> automatic, ClipMode mode, ClipEdit edit,
        IReadOnlyList<Engagement>? fights = null, IReadOnlyList<RoundStart>? rounds = null) =>
        ClipSections.Apply(automatic, mode, edit, Chunks, End, 0,
            fights ?? Array.Empty<Engagement>(), rounds ?? Array.Empty<RoundStart>());

    private static readonly ChunkRun[] Automatic = { Run(2, 3, RunKind.Fight, Fight(4)), Run(7, 7, RunKind.Fight, Fight(19)) };

    [Fact]
    public void With_nothing_marked_a_reel_is_exactly_the_automatic_cut()
    {
        Assert.Same(Automatic, Apply(Automatic, ClipMode.Highlights, new ClipEdit()));
    }

    [Fact]
    public void A_marked_section_adds_to_the_reel_and_joins_what_it_touches()
    {
        var edit = new ClipEdit { Added = new[] { new ChunkSpan(4, 5) } };

        Assert.Equal(new[] { (2, 5), (7, 7) }, Spans(Apply(Automatic, ClipMode.Highlights, edit, new[] { Fight(4), Fight(19) })));
    }

    [Fact]
    public void A_dropped_fight_leaves_the_reel()
    {
        var edit = new ClipEdit { Removed = new[] { new ChunkSpan(7, 7) } };

        IReadOnlyList<ChunkRun> runs = Apply(Automatic, ClipMode.Highlights, edit, new[] { Fight(4), Fight(19) });

        ChunkRun run = Assert.Single(runs);
        Assert.Equal((2, 3), (run.FirstIndex, run.LastIndex));
        Assert.Equal(RunKind.Fight, run.Kind);
    }

    [Fact]
    public void A_whole_clip_with_sections_marked_keeps_only_those()
    {
        var edit = new ClipEdit { Added = new[] { new ChunkSpan(5, 6), new ChunkSpan(9, 10) } };

        IReadOnlyList<ChunkRun> runs = Apply(Automatic, ClipMode.Whole, edit);

        Assert.Equal(new[] { (5, 6), (9, 10) }, Spans(runs));
        Assert.All(runs, r => Assert.Equal(RunKind.Manual, r.Kind));
        Assert.All(runs, r => Assert.Equal("Section", r.Label));
    }

    [Fact]
    public void A_whole_clip_with_only_drops_is_the_clip_minus_them()
    {
        var edit = new ClipEdit { Removed = new[] { new ChunkSpan(1, 2), new ChunkSpan(10, 10) } };

        Assert.Equal(new[] { (3, 9) }, Spans(Apply(Automatic, ClipMode.Whole, edit)));
    }

    [Fact]
    public void A_section_holding_a_kill_is_a_fight_named_for_it()
    {
        var edit = new ClipEdit { Added = new[] { new ChunkSpan(6, 8) } };

        ChunkRun run = Assert.Single(Apply(Automatic, ClipMode.Whole, edit, new[] { Fight(4, 1), Fight(19, 1) }));

        Assert.Equal(RunKind.Fight, run.Kind);
        Assert.Equal(1, run.Round);
        Assert.Single(run.Engagements);
    }

    [Fact]
    public void Pieces_split_where_the_round_changes_unless_a_marked_section_bridges_it()
    {
        // Round 2 starts at 15s, the start of chunk 6.
        var rounds = new[] { new RoundStart(TimeSpan.Zero, 1), new RoundStart(TimeSpan.FromSeconds(15), 2) };
        ChunkRun[] automatic = { Run(4, 5, RunKind.Fight, Fight(12, 1)), Run(6, 7, RunKind.Fight, Fight(16, 2)) };
        var fights = new[] { Fight(12, 1), Fight(16, 2) };

        // Dropping something elsewhere forces the rebuild; the two rounds stay two pieces.
        var drop = new ClipEdit { Removed = new[] { new ChunkSpan(10, 10) } };
        Assert.Equal(new[] { (4, 5), (6, 7) }, Spans(Apply(automatic, ClipMode.Highlights, drop, fights, rounds)));

        // A section marked across the change says that footage is wanted in one piece.
        var bridge = new ClipEdit { Added = new[] { new ChunkSpan(5, 6) } };
        ChunkRun run = Assert.Single(Apply(automatic, ClipMode.Highlights, bridge, fights, rounds));
        Assert.Equal((4, 7), (run.FirstIndex, run.LastIndex));
        Assert.Null(run.Round);
    }

    [Fact]
    public void Sections_outside_the_footage_are_ignored_and_reversed_ends_are_put_in_order()
    {
        var edit = new ClipEdit { Added = new[] { new ChunkSpan(9, 14), new ChunkSpan(40, 50), new ChunkSpan(3, 1) } };

        Assert.Equal(new[] { (1, 3), (9, 10) }, Spans(Apply(Automatic, ClipMode.Whole, edit)));
    }

    [Fact]
    public void Marking_merges_with_what_it_touches_and_clears_a_drop_beneath_it()
    {
        ClipEdit edit = new();
        edit = ClipSections.Mark(edit, new ChunkSpan(2, 3), keep: true);
        edit = ClipSections.Mark(edit, new ChunkSpan(4, 6), keep: true);
        edit = ClipSections.Mark(edit, new ChunkSpan(5, 9), keep: false);

        Assert.Equal(new[] { new ChunkSpan(2, 4) }, edit.Added);
        Assert.Equal(new[] { new ChunkSpan(5, 9) }, edit.Removed);

        edit = ClipSections.Mark(edit, new ChunkSpan(6, 6), keep: true);
        Assert.Equal(new[] { new ChunkSpan(5, 5), new ChunkSpan(7, 9) }, edit.Removed);

        edit = ClipSections.Clear(edit, new ChunkSpan(1, 10));
        Assert.False(edit.HasSections);
    }

    [Fact]
    public void Sections_survive_a_save_and_load()
    {
        string path = Path.Combine(Path.GetTempPath(), "sclip-sections-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var edits = new ClipEdits();
            var edit = new ClipEdit
            {
                CutQuietStretches = true,
                Added = new[] { new ChunkSpan(2, 4) },
                Removed = new[] { new ChunkSpan(9, 9) },
            };
            edits.Set("clip", edit);
            edits.Save(path);

            Assert.Equal(edit, ClipEdits.Load(path).For("clip"));
            Assert.True(new ClipEdit { Removed = new[] { new ChunkSpan(1, 1) } }.HasSections);
            Assert.True(edit.WithoutSections() is { HasSections: false, CutQuietStretches: true });
        }
        finally
        {
            File.Delete(path);
        }
    }
}

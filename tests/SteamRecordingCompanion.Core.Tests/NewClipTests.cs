using System.Buffers.Binary;
using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Thumbnails;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

/// <summary>
/// Saving a piece of a clip as a new Steam clip. The strongest checks are round trips against
/// Steam's own files: rewriting a real clip.pb or session.mpd with the values it already holds
/// must give back the same bytes, so nothing Steam wrote is lost or reformatted.
/// </summary>
public sealed class NewClipTests
{
    private static string Fixture(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "Fixtures" }.Concat(parts).ToArray());

    private const string Trimmed = "clip_730_20261204_170544";
    private const string Match = "clip_730_20261207_211904";

    public static TheoryData<string> Manifests => new()
    {
        Path.Combine(Trimmed, "clip.pb"), Path.Combine(Match, "clip.pb"),
        "clip_cropped_41707ms.pb", "clip_cropped_42037ms.pb", "clip_cropped_7435ms.pb",
        "clip_uncropped_120000ms.pb", "clip_uncropped_120000ms_b.pb",
    };

    [Theory]
    [MemberData(nameof(Manifests))]
    public void Every_real_clip_pb_is_written_back_byte_for_byte(string file)
    {
        byte[] bytes = File.ReadAllBytes(Fixture(file));

        Assert.Equal(bytes, ProtobufMessage.Parse(bytes)!.ToArray());
    }

    [Theory]
    [InlineData(Trimmed, 229143, 52839, 135347931L, "Counter-Strike 2 - 2026-12-04 6:05:41 PM")]
    [InlineData(Match, 3100901, 2234190, 3653519959L, "Counter-Strike 2 - 2026-12-07 10:19:04 PM")]
    public void A_clip_pb_rewritten_with_its_own_values_is_unchanged(
        string clip, long start, long length, long bytes, string name)
    {
        byte[] original = File.ReadAllBytes(Fixture(clip, "clip.pb"));

        Assert.Equal(original, NewClip.Manifest(original, start, length, bytes, name));
    }

    [Fact]
    public void A_new_clip_pb_reads_back_with_the_new_start_length_and_name_and_the_rest_as_it_was()
    {
        byte[] original = File.ReadAllBytes(Fixture(Match, "clip.pb"));
        ClipManifest before = ClipManifest.Parse(original)!;

        byte[] written = NewClip.Manifest(original, 4061000, 30000, 12345, "Counter-Strike 2 - 2026-12-08 9:00:00 AM")!;
        ClipManifest after = ClipManifest.Parse(written)!;

        Assert.Equal(TimeSpan.FromMilliseconds(4061000), after.StartInSession);
        Assert.Equal(TimeSpan.FromMilliseconds(30000), after.Duration);
        Assert.Equal("Counter-Strike 2 - 2026-12-08 9:00:00 AM", after.SuggestedName);
        Assert.Equal(before.TimelineFile, after.TimelineFile);
        Assert.Equal(before.VideoSessionFolder, after.VideoSessionFolder);
        Assert.Equal(before.VideoSessionOffset, after.VideoSessionOffset);
        Assert.Equal(before.SessionStart, after.SessionStart);
        Assert.Equal(before.Attributes, after.Attributes);
        Assert.Equal(before.Stats, after.Stats);
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));

        // Both places Steam keeps the length.
        ProtobufMessage session = ProtobufMessage.Parse(ProtobufMessage.Parse(written)!.Find(1)!.Bytes)!;
        ProtobufMessage video = ProtobufMessage.Parse(session.Find(5)!.Bytes)!;
        Assert.Equal(30000UL, session.Find(4)!.Value);
        Assert.Equal(30000UL, video.Find(3)!.Value);
    }

    [Fact]
    public void A_clip_pb_without_a_name_gets_one_in_field_order()
    {
        byte[] original = File.ReadAllBytes(Fixture("clip_uncropped_120000ms.pb"));

        byte[] written = NewClip.Manifest(original, 2019298, 9000, 1, "Counter-Strike 2 - 2026-12-08 9:00:00 AM")!;

        List<int> order = ProtobufMessage.Parse(written)!.Fields.Select(f => f.Number).ToList();
        Assert.Equal(order.OrderBy(n => n), order);
        Assert.Equal("Counter-Strike 2 - 2026-12-08 9:00:00 AM", ClipManifest.Parse(written)!.SuggestedName);
    }

    [Theory]
    [InlineData(Trimmed, 203202, 52839)]
    [InlineData(Match, 3069813, 2234190)]
    public void A_session_mpd_rewritten_with_its_own_values_is_unchanged(string clip, long start, long length)
    {
        string mpd = Directory.GetFiles(Fixture(clip, "video"), "session.mpd", SearchOption.AllDirectories).Single();
        string text = File.ReadAllText(mpd);

        Assert.Equal(text, NewClip.Mpd(text, start, length));
    }

    [Theory]
    [InlineData(52839, "PT52.839S")]
    [InlineData(203202, "PT3M23.202S")]
    [InlineData(2234190, "PT37M14.19S")]
    [InlineData(3069813, "PT51M9.813S")]
    [InlineData(15000, "PT15.0S")]
    [InlineData(7200000, "PT2H0M0.0S")]
    public void Lengths_are_written_the_way_steam_writes_them(long ms, string expected) =>
        Assert.Equal(expected, NewClip.IsoDuration(ms));

    [Fact]
    public void Steam_names_the_folder_in_utc_and_the_clip_in_local_time()
    {
        var savedAt = new DateTimeOffset(2026, 12, 4, 18, 5, 41, TimeSpan.FromHours(1));

        Assert.Equal(("clip_730_20261204_170541", "Counter-Strike 2 - 2026-12-04 6:05:41 PM"),
            NewClip.Names(730, "Counter-Strike 2", savedAt));
    }

    [Fact]
    public void The_game_is_taken_from_steams_name_for_the_original()
    {
        ClipManifest m = ClipManifest.Parse(File.ReadAllBytes(Fixture(Trimmed, "clip.pb")))!;
        Assert.Equal("Counter-Strike 2", NewClip.GameOf(m));
        Assert.Equal("Counter-Strike 2", NewClip.GameOf(m with { SuggestedName = null }));
    }

    // Measured on the real clip: chunk 1 decodes from 201.0439s, chunk 2 from 204.0432s, and the
    // clip itself starts at 203.202s and runs 52.839s.
    [Fact]
    public void The_first_chunk_of_a_trimmed_clip_starts_where_the_clip_does()
    {
        Assert.Equal((203202L, 841L), NewClip.Window(201.0439, 204.0432, 203202, 256041));
    }

    [Fact]
    public void A_middle_run_runs_from_its_keyframe_to_the_next_rounded_inward()
    {
        Assert.Equal((207044L, 14999L), NewClip.Window(207.0439, 222.0435, 203202, 256041));
    }

    [Fact]
    public void A_run_ending_the_clip_ends_where_the_clip_does()
    {
        Assert.Equal((252044L, 3997L), NewClip.Window(252.0435, null, 203202, 256041));
    }
}

/// <summary>The saver end to end, on the real clip's metadata with stand-in chunks that carry real decode times.</summary>
public sealed class ClipSaverTests : IDisposable
{
    private const string Name = "clip_730_20261204_170544";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sclip-save-" + Guid.NewGuid().ToString("N"));
    private string Clips => Path.Combine(_root, "clips");
    private static readonly DateTimeOffset SavedAt = new(2026, 12, 7, 22, 30, 5, TimeSpan.FromHours(1));

    public ClipSaverTests()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", Name);
        string target = Path.Combine(Clips, Name);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        // 19 chunks on Steam's offset grid, as measured: video in microseconds, audio at 48 kHz.
        string video = Path.Combine(target, "video", "bg_730_20261204_153950");
        for (int i = 1; i <= 19; i++)
        {
            double at = 201.0439 + (3 * (i - 1));
            File.WriteAllBytes(Path.Combine(video, ClipSaver.ChunkName(0, i)), Chunk((ulong)Math.Round(at * 1_000_000), i));
            File.WriteAllBytes(Path.Combine(video, ClipSaver.ChunkName(1, i)), Chunk((ulong)Math.Round(at * 48_000), i));
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>A media segment holding just a moof/traf/tfdt and a payload unique to it.</summary>
    private static byte[] Chunk(ulong decodeTime, int n)
    {
        byte[] tfdt = Box("tfdt", new byte[] { 1, 0, 0, 0 }.Concat(BigEndian(decodeTime)).ToArray());
        byte[] moof = Box("moof", Box("traf", tfdt));
        return moof.Concat(Box("mdat", Enumerable.Repeat((byte)n, 100 + n).ToArray())).ToArray();
    }

    private static byte[] BigEndian(ulong v)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, v);
        return b;
    }

    private static byte[] Box(string type, byte[] payload)
    {
        var b = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)b.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        payload.CopyTo(b, 8);
        return b;
    }

    /// <summary>Writes a stand-in jpg wherever FFmpeg is asked for a frame.</summary>
    private sealed class FrameRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken ct = default)
        {
            File.WriteAllBytes(arguments[^1], new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            return Task.FromResult(new ProcessResult(0, "", ""));
        }
    }

    private ClipFolder Original() => ClipFolder.Discover(_root).Single(c => c.FolderName == Name);

    private Task<ClipFolder> Save(ChunkSpan span) =>
        new ClipSaver(new ChunkFrames(new FrameRunner())).SaveAsync(Original(), span, SavedAt);

    [Fact]
    public async Task Saves_a_clip_beside_the_original_that_reads_as_a_steam_clip()
    {
        ClipFolder made = await Save(new ChunkSpan(3, 7));

        Assert.Equal("clip_730_20261207_213005", made.FolderName);
        Assert.Equal(Clips, Path.GetDirectoryName(made.Path));
        Assert.Equal(TimeSpan.FromMilliseconds(207044 + 25941), made.Manifest.StartInSession);
        Assert.Equal(TimeSpan.FromMilliseconds(14999), made.Manifest.Duration);
        Assert.Equal("Counter-Strike 2 - 2026-12-07 10:30:05 PM", made.Manifest.SuggestedName);
        Assert.NotNull(made.TimelinePath);
        Assert.NotNull(made.ThumbnailPath);
        Assert.Equal(2, ClipFolder.Discover(_root).Count);
        Assert.Empty(Directory.GetDirectories(Clips, ".*"));
    }

    [Fact]
    public async Task The_chunks_are_byte_copies_renumbered_from_one()
    {
        ClipFolder original = Original();
        ClipFolder made = await Save(new ChunkSpan(3, 7));

        foreach (int stream in new[] { 0, 1 })
        {
            IReadOnlyList<string> from = DashSegments.Chunks(original.VideoPath, stream);
            IReadOnlyList<string> to = DashSegments.Chunks(made.VideoPath, stream);
            Assert.Equal(5, to.Count);
            for (int i = 0; i < 5; i++) Assert.Equal(File.ReadAllBytes(from[i + 2]), File.ReadAllBytes(to[i]));
            Assert.Equal(File.ReadAllBytes(DashSegments.InitPath(original.VideoPath, stream)),
                File.ReadAllBytes(DashSegments.InitPath(made.VideoPath, stream)));
        }
    }

    [Fact]
    public async Task The_size_steam_records_is_everything_in_the_folder_but_clip_pb()
    {
        ClipFolder made = await Save(new ChunkSpan(1, 19));

        long size = Directory.GetFiles(made.Path, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "clip.pb")
            .Sum(f => new FileInfo(f).Length);
        ProtobufMessage pb = ProtobufMessage.Parse(File.ReadAllBytes(Path.Combine(made.Path, "clip.pb")))!;
        Assert.Equal((ulong)size, pb.Find(6)!.Value);
    }

    [Fact]
    public async Task Saving_every_chunk_gives_back_the_original_clip_window()
    {
        ClipFolder original = Original();
        ClipFolder made = await Save(new ChunkSpan(1, 19));

        Assert.Equal(original.Manifest.StartInSession, made.Manifest.StartInSession);
        Assert.Equal(original.Manifest.Duration, made.Manifest.Duration);
        Assert.Equal(File.ReadAllText(Path.Combine(original.VideoPath, "session.mpd")),
            File.ReadAllText(Path.Combine(made.VideoPath, "session.mpd")));
    }

    [Fact]
    public async Task A_second_save_in_the_same_second_takes_the_next_name()
    {
        ClipFolder a = await Save(new ChunkSpan(1, 2));
        ClipFolder b = await Save(new ChunkSpan(3, 4));

        Assert.Equal("clip_730_20261207_213005", a.FolderName);
        Assert.Equal("clip_730_20261207_213006", b.FolderName);
    }

    [Fact]
    public async Task A_failure_leaves_no_folder_behind_and_the_original_untouched()
    {
        string mpd = Path.Combine(Original().VideoPath, "session.mpd");
        File.WriteAllText(mpd, "<MPD/>");
        string[] before = Directory.GetFileSystemEntries(Clips, "*", SearchOption.AllDirectories);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(new ChunkSpan(3, 7)));

        Assert.Equal(before, Directory.GetFileSystemEntries(Clips, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Chunks_outside_the_clip_are_refused()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Save(new ChunkSpan(18, 20)));
    }
}

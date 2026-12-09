using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Steam;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

/// <summary>
/// Deleting processed clips. Nothing goes unless the file it was turned into is proved, by the
/// hash of its video, to be the one checked against it; partial outputs only when asked.
/// </summary>
public sealed class ClipCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sclip-clean-" + Guid.NewGuid().ToString("N"));
    private string Clips => Path.Combine(_root, "clips");
    private string Output => Path.Combine(_root, "out");
    private string Trash => Path.Combine(_root, "trash");
    private readonly ProcessedClipLog _log;
    private readonly Hasher _hasher = new();
    private readonly Bin _bin;

    public ClipCleanupTests()
    {
        Directory.CreateDirectory(Output);
        _log = new ProcessedClipLog(Array.Empty<ProcessedClip>(), Path.Combine(_root, "processed.json"));
        _bin = new Bin(Trash);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>Hashes a file as its text, so a test controls the "video" by what it writes.</summary>
    private sealed class Hasher : IVideoStreamHasher
    {
        public int Calls;
        public Task<string> HashAsync(string filePath, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(File.ReadAllText(filePath));
        }
    }

    private sealed class Bin(string trash) : IRecycleBin
    {
        public bool IsAvailable { get; set; } = true;
        public bool Declines { get; set; }

        public bool Recycle(string folder)
        {
            if (Declines) return false;
            Directory.CreateDirectory(trash);
            Directory.Move(folder, Path.Combine(trash, Path.GetFileName(folder)));
            return true;
        }
    }

    /// <summary>A copy of the real trimmed clip, moved in time so each has its own identity.</summary>
    private ClipFolder Clip(string name, long start)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "clip_730_20261204_170544");
        string target = Path.Combine(Clips, name);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        string video = Path.Combine(target, "video", "bg_730_20261204_153950");
        for (int i = 1; i <= 3; i++)
            File.WriteAllBytes(Path.Combine(video, ClipSaver.ChunkName(0, i)), new byte[] { (byte)i });

        string pb = Path.Combine(target, "clip.pb");
        File.WriteAllBytes(pb, NewClip.Manifest(File.ReadAllBytes(pb), start, 52839, 1, "x")!);
        return ClipFolder.TryRead(target)!;
    }

    private string Out(string name, string video)
    {
        string path = Path.Combine(Output, name);
        File.WriteAllText(path, video);
        return path;
    }

    private void Processed(ClipFolder clip, string output, string? md5, bool cut = false, long? bytes = null) =>
        _log.MarkRemuxed(clip.Manifest.Id, clip.FolderName, "t", output, cutToHighlights: cut,
            outputVideoMd5: md5, sourceBytes: bytes ?? ClipFolder.ContentBytes(clip.Path));

    private IReadOnlyList<CleanupCandidate> Plan() => ClipCleanup.Plan(ClipFolder.Discover(_root), _log);

    private ClipCleanup Cleanup(ClipRemuxService? remux = null) => new(_hasher, _bin, remux);

    [Fact]
    public async Task A_whole_clip_whose_output_still_hashes_the_same_goes_to_the_bin()
    {
        ClipFolder clip = Clip("clip_730_20261201_100000", 100000);
        Processed(clip, Out("a.mp4", "video-a"), "video-a");

        CleanupCandidate c = Assert.Single(Plan());
        Assert.Equal(CleanupGroup.Whole, c.Group);
        Assert.True(c.Bytes > 0);

        CleanupOutcome done = Assert.Single(await Cleanup().RecycleAsync(new[] { c }, _log));

        Assert.True(done.Recycled, done.Reason);
        Assert.False(Directory.Exists(clip.Path));
        Assert.True(Directory.Exists(Path.Combine(Trash, clip.FolderName)));
        Assert.NotNull(ProcessedClipLog.Load(Path.Combine(_root, "processed.json")).Find(clip.Manifest.Id)!.SourceDeletedAt);
    }

    [Fact]
    public async Task An_output_that_has_changed_since_keeps_the_clip()
    {
        ClipFolder clip = Clip("clip_730_20261201_100000", 100000);
        string output = Out("a.mp4", "video-a");
        Processed(clip, output, "video-a");
        CleanupCandidate c = Assert.Single(Plan());

        File.WriteAllText(output, "re-encoded");
        CleanupOutcome done = Assert.Single(await Cleanup().RecycleAsync(new[] { c }, _log));

        Assert.False(done.Recycled);
        Assert.Contains("not the file", done.Reason);
        Assert.True(Directory.Exists(clip.Path));
    }

    [Fact]
    public async Task An_output_deleted_after_the_list_was_drawn_keeps_the_clip()
    {
        ClipFolder clip = Clip("clip_730_20261201_100000", 100000);
        string output = Out("a.mp4", "video-a");
        Processed(clip, output, "video-a");
        CleanupCandidate c = Assert.Single(Plan());

        File.Delete(output);
        CleanupOutcome done = Assert.Single(await Cleanup().RecycleAsync(new[] { c }, _log));

        Assert.False(done.Recycled);
        Assert.True(Directory.Exists(clip.Path));
    }

    [Fact]
    public void A_missing_output_or_a_changed_folder_is_blocked_with_the_reason()
    {
        ClipFolder gone = Clip("clip_730_20261201_100000", 100000);
        Processed(gone, Path.Combine(Output, "gone.mp4"), "x");
        ClipFolder changed = Clip("clip_730_20261201_110000", 200000);
        Processed(changed, Out("b.mp4", "b"), "b", bytes: 1);

        Dictionary<string, CleanupCandidate> plan = Plan().ToDictionary(c => c.Clip.FolderName);

        Assert.Equal(CleanupGroup.Blocked, plan[gone.FolderName].Group);
        Assert.Contains("no longer where it was written", plan[gone.FolderName].Reason);
        Assert.Equal(CleanupGroup.Blocked, plan[changed.FolderName].Group);
        Assert.Contains("changed", plan[changed.FolderName].Reason);
    }

    [Fact]
    public void A_reel_is_partial_and_unprocessed_clips_are_not_listed()
    {
        ClipFolder reel = Clip("clip_730_20261201_100000", 100000);
        Processed(reel, Out("r.mp4", "r"), "r", cut: true);
        Clip("clip_730_20261201_110000", 200000);

        CleanupCandidate c = Assert.Single(Plan());
        Assert.Equal(CleanupGroup.Partial, c.Group);
    }

    [Fact]
    public void Without_a_fingerprint_reels_and_joins_are_blocked_but_a_lone_whole_clip_is_checked_live()
    {
        ClipFolder reel = Clip("clip_730_20261201_100000", 100000);
        Processed(reel, Out("r.mp4", "r"), md5: null, cut: true);
        ClipFolder a = Clip("clip_730_20261201_110000", 200000);
        ClipFolder b = Clip("clip_730_20261201_120000", 300000);
        string joined = Out("j.mp4", "j");
        Processed(a, joined, md5: null);
        Processed(b, joined, md5: null);
        ClipFolder lone = Clip("clip_730_20261201_130000", 400000);
        Processed(lone, Out("l.mp4", "l"), md5: null);

        Dictionary<string, CleanupCandidate> plan = Plan().ToDictionary(c => c.Clip.FolderName);

        Assert.Equal(CleanupGroup.Blocked, plan[reel.FolderName].Group);
        Assert.Equal(CleanupGroup.Blocked, plan[a.FolderName].Group);
        Assert.Contains("joined", plan[a.FolderName].Reason);
        Assert.Equal(CleanupGroup.Whole, plan[lone.FolderName].Group);
        Assert.True(plan[lone.FolderName].CheckedLive);
    }

    [Fact]
    public async Task A_clip_with_no_fingerprint_is_kept_when_it_cannot_be_checked_live()
    {
        ClipFolder lone = Clip("clip_730_20261201_130000", 400000);
        Processed(lone, Out("l.mp4", "l"), md5: null);

        CleanupOutcome done = Assert.Single(await Cleanup(remux: null).RecycleAsync(Plan(), _log));

        Assert.False(done.Recycled);
        Assert.True(Directory.Exists(lone.Path));
    }

    [Fact]
    public async Task A_joined_output_is_hashed_once_for_all_its_clips()
    {
        ClipFolder a = Clip("clip_730_20261201_110000", 200000);
        ClipFolder b = Clip("clip_730_20261201_120000", 300000);
        string joined = Out("j.mp4", "j");
        Processed(a, joined, "j");
        Processed(b, joined, "j");

        IReadOnlyList<CleanupOutcome> done = await Cleanup().RecycleAsync(Plan(), _log);

        Assert.All(done, d => Assert.True(d.Recycled, d.Reason));
        Assert.Equal(1, _hasher.Calls);
    }

    [Fact]
    public async Task An_output_moved_into_uploaded_by_an_older_version_is_still_found()
    {
        ClipFolder clip = Clip("clip_730_20261201_100000", 100000);
        string written = Path.Combine(Output, "a.mp4");
        Directory.CreateDirectory(Path.Combine(Output, "uploaded"));
        File.WriteAllText(Path.Combine(Output, "uploaded", "a.mp4"), "video-a");
        Processed(clip, written, "video-a");

        CleanupCandidate c = Assert.Single(Plan());
        Assert.Equal(CleanupGroup.Whole, c.Group);
        Assert.True(Assert.Single(await Cleanup().RecycleAsync(new[] { c }, _log)).Recycled);
    }

    [Fact]
    public async Task A_bin_that_declines_keeps_the_clip_and_no_bin_at_all_deletes_nothing()
    {
        ClipFolder clip = Clip("clip_730_20261201_100000", 100000);
        Processed(clip, Out("a.mp4", "video-a"), "video-a");

        _bin.Declines = true;
        Assert.False(Assert.Single(await Cleanup().RecycleAsync(Plan(), _log)).Recycled);
        Assert.Null(_log.Find(clip.Manifest.Id)!.SourceDeletedAt);

        _bin.IsAvailable = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cleanup().RecycleAsync(Plan(), _log));
        Assert.True(Directory.Exists(clip.Path));
    }

    [Fact]
    public void The_log_follows_a_joined_output_when_it_moves()
    {
        _log.MarkRemuxed("a", "f", "t", "/o/j.mp4");
        _log.MarkRemuxed("b", "f", "t", "/o/j.mp4");
        _log.MarkRemuxed("c", "f", "t", "/o/c.mp4");

        _log.MoveOutput("/o/j.mp4", "/o/uploaded/j.mp4");

        Assert.Equal("/o/uploaded/j.mp4", _log.Find("a")!.OutputPath);
        Assert.Equal("/o/uploaded/j.mp4", _log.Find("b")!.OutputPath);
        Assert.Equal("/o/c.mp4", _log.Find("c")!.OutputPath);
    }
}

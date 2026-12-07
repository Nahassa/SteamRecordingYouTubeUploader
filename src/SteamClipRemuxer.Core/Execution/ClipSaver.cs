using System.Security.Cryptography;
using SteamClipRemuxer.Core.Configuration;
using SteamClipRemuxer.Core.Steam;
using SteamClipRemuxer.Core.Thumbnails;

namespace SteamClipRemuxer.Core.Execution;

/// <summary>
/// Saves a run of chunks from a Steam clip as a new clip beside it, in Steam's own layout, so
/// Steam, this app and anything else that reads clip folders takes it for one Steam saved.
///
/// Nothing is encoded or muxed: the chunks and init segments are copied byte for byte, as
/// Steam copies them when you trim, and only clip.pb and session.mpd are rewritten. The folder
/// is built under a hidden name and renamed into place only once every chunk has been read back
/// and matched against its source and the new clip.pb reads back as intended, so a failure
/// leaves nothing that looks like a clip. The original is only ever read.
/// </summary>
public sealed class ClipSaver
{
    private readonly ChunkFrames _frames;

    public ClipSaver(ChunkFrames frames) => _frames = frames;

    /// <summary>Saves chunks <paramref name="span"/> of a clip; returns the new clip as read back from disk.</summary>
    public async Task<ClipFolder> SaveAsync(
        ClipFolder clip, ChunkSpan span, DateTimeOffset savedAt, CancellationToken ct = default)
    {
        ClipManifest original = clip.Manifest;
        string videoFolder = clip.VideoPath;

        int[] streams = new[] { DashSegments.VideoStream, DashSegments.AudioStream }
            .Where(s => DashSegments.HasStream(videoFolder, s))
            .ToArray();
        if (!streams.Contains(DashSegments.VideoStream))
            throw new InvalidOperationException("The clip has no video chunks to save.");

        IReadOnlyList<string> video = DashSegments.Chunks(videoFolder, DashSegments.VideoStream);
        if (span.First < 1 || span.Last > video.Count || span.Last < span.First)
            throw new ArgumentOutOfRangeException(nameof(span), $"Chunks {span.First}-{span.Last} are not in a clip of {video.Count}.");

        foreach (int stream in streams)
        {
            if (DashSegments.Chunks(videoFolder, stream).Count < span.Last)
                throw new InvalidOperationException($"Stream {stream} has fewer chunks than the video; the clip folder is incomplete.");
        }

        // Where the run sits, read from the chunks themselves.
        string init = DashSegments.InitPath(videoFolder, DashSegments.VideoStream);
        double first = Fmp4.StartSeconds(init, video[span.First - 1])
            ?? throw new InvalidOperationException($"Chunk {span.First} has no decode time.");
        double? next = span.Last < video.Count
            ? Fmp4.StartSeconds(init, video[span.Last])
                ?? throw new InvalidOperationException($"Chunk {span.Last + 1} has no decode time.")
            : null;

        long offset = (long)original.VideoSessionOffset.TotalMilliseconds;
        long clipStart = (long)original.StartInSession.TotalMilliseconds - offset;
        long clipEnd = clipStart + (long)original.Duration.TotalMilliseconds;
        (long start, long length) = NewClip.Window(first, next, clipStart, clipEnd);

        // Steam's names, from the moment of saving; one second on if that folder is taken.
        string root = Path.GetDirectoryName(clip.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!;
        (string folder, string name) = NewClip.Names(original.AppId, NewClip.GameOf(original), savedAt);
        while (Directory.Exists(Path.Combine(root, folder)))
        {
            savedAt = savedAt.AddSeconds(1);
            (folder, name) = NewClip.Names(original.AppId, NewClip.GameOf(original), savedAt);
        }

        string target = Path.Combine(root, folder);
        string staging = Path.Combine(root, "." + folder + ".saving");

        try
        {
            Directory.CreateDirectory(staging);
            await WriteAsync(clip, span, streams, start, length, staging, ct).ConfigureAwait(false);

            byte[] pb = NewClip.Manifest(
                    await File.ReadAllBytesAsync(Path.Combine(clip.Path, "clip.pb"), ct).ConfigureAwait(false),
                    start + offset, length, FolderBytes(staging), name)
                ?? throw new InvalidOperationException("The clip's clip.pb does not have the layout this was built on; nothing was saved.");
            await File.WriteAllBytesAsync(Path.Combine(staging, "clip.pb"), pb, ct).ConfigureAwait(false);

            Verify(clip, span, streams, staging, start + offset, length);

            Directory.Move(staging, target);
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }

        return ClipFolder.TryRead(target)
            ?? throw new InvalidOperationException($"The new clip {folder} was written but does not read back as a clip.");
    }

    private async Task WriteAsync(
        ClipFolder clip, ChunkSpan span, int[] streams, long start, long length, string staging, CancellationToken ct)
    {
        // The session's timeline, as Steam carries it in every clip.
        string timelines = Path.Combine(clip.Path, "timelines");
        if (Directory.Exists(timelines))
        {
            string to = Directory.CreateDirectory(Path.Combine(staging, "timelines")).FullName;
            foreach (string file in Directory.GetFiles(timelines))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        string videoName = Path.GetFileName(clip.VideoPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string video = Directory.CreateDirectory(Path.Combine(staging, "video", videoName)).FullName;

        foreach (int stream in streams)
        {
            string init = DashSegments.InitPath(clip.VideoPath, stream);
            File.Copy(init, Path.Combine(video, Path.GetFileName(init)));

            IReadOnlyList<string> chunks = DashSegments.Chunks(clip.VideoPath, stream);
            for (int i = span.First; i <= span.Last; i++)
            {
                ct.ThrowIfCancellationRequested();
                await CopyAsync(chunks[i - 1], Path.Combine(video, ChunkName(stream, i - span.First + 1)), ct).ConfigureAwait(false);
            }
        }

        string mpd = Path.Combine(clip.VideoPath, "session.mpd");
        string text = NewClip.Mpd(await File.ReadAllTextAsync(mpd, ct).ConfigureAwait(false), start, length)
            ?? throw new InvalidOperationException("The clip's session.mpd has no start or length to rewrite; nothing was saved.");
        await File.WriteAllTextAsync(Path.Combine(video, "session.mpd"), text, ct).ConfigureAwait(false);

        // Steam's thumbnail is a full-size still; the opening frame of the new clip stands in.
        // A clip without one is still a clip, so a frame that will not come is not a failure.
        int width = clip.Manifest.Width > 0 ? clip.Manifest.Width : 1280;
        int height = clip.Manifest.Height > 0 ? clip.Manifest.Height : 720;
        byte[]? thumbnail = await _frames.ExtractAsync(clip.VideoPath, span.First, width, height, ct, quality: 2).ConfigureAwait(false);
        if (thumbnail is not null)
            await File.WriteAllBytesAsync(Path.Combine(staging, "thumbnail.jpg"), thumbnail, ct).ConfigureAwait(false);
    }

    private static async Task CopyAsync(string from, string to, CancellationToken ct)
    {
        await using FileStream source = new(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        await using FileStream target = new(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        await source.CopyToAsync(target, ct).ConfigureAwait(false);
    }

    public static string ChunkName(int stream, int number) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"chunk-stream{stream}-{number:00000}.m4s");

    /// <summary>What Steam puts in clip.pb field 6: the size of everything in the folder but clip.pb.</summary>
    public static long FolderBytes(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFileName(f), "clip.pb", StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(Path.GetDirectoryName(f), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal))
            .Sum(f => new FileInfo(f).Length);

    /// <summary>Reads the new clip back and checks it against what was meant, before it is given a clip's name.</summary>
    private static void Verify(ClipFolder clip, ChunkSpan span, int[] streams, string staging, long start, long length)
    {
        ClipManifest written = ClipManifest.Parse(File.ReadAllBytes(Path.Combine(staging, "clip.pb")))
            ?? throw new InvalidOperationException("The new clip.pb does not read back.");
        ClipManifest original = clip.Manifest;

        if ((long)written.StartInSession.TotalMilliseconds != start
            || (long)written.Duration.TotalMilliseconds != length
            || written.TimelineFile != original.TimelineFile
            || written.VideoSessionFolder != original.VideoSessionFolder
            || written.VideoSessionOffset != original.VideoSessionOffset
            || written.AppId != original.AppId)
        {
            throw new InvalidOperationException("The new clip.pb reads back differently from what was written.");
        }

        string video = Path.Combine(staging, "video", original.VideoSessionFolder.Length > 0
            ? original.VideoSessionFolder
            : Path.GetFileName(clip.VideoPath.TrimEnd(Path.DirectorySeparatorChar)));

        foreach (int stream in streams)
        {
            IReadOnlyList<string> source = DashSegments.Chunks(clip.VideoPath, stream);
            IReadOnlyList<string> copied = DashSegments.Chunks(video, stream);
            if (copied.Count != span.Last - span.First + 1)
                throw new InvalidOperationException($"Stream {stream}: {copied.Count} chunks were written, not {span.Last - span.First + 1}.");

            for (int i = 0; i < copied.Count; i++)
            {
                if (!Hash(copied[i]).AsSpan().SequenceEqual(Hash(source[span.First - 1 + i])))
                    throw new InvalidOperationException($"Chunk {i + 1} of stream {stream} does not match chunk {span.First + i} of the original.");
            }
        }
    }

    private static byte[] Hash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return MD5.HashData(stream);
    }
}

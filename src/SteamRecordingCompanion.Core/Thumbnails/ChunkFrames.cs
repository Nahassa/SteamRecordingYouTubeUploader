using System.Globalization;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Steam;

namespace SteamRecordingCompanion.Core.Thumbnails;

/// <summary>
/// One small frame from the start of a Steam chunk, for the strip under the timeline.
///
/// Every chunk opens on a keyframe, so its first frame is the one place in it that decodes on
/// its own, and it is exactly where a cut on that chunk would begin. FFmpeg reads the init
/// segment and the chunk straight from Steam's folder through its concat protocol - nothing is
/// copied - and is told to skip everything but keyframes: about 0.1s a frame on a real clip.
/// </summary>
public sealed class ChunkFrames
{
    private readonly IProcessRunner _runner;
    private readonly string _ffmpegPath;

    public ChunkFrames(IProcessRunner runner, string ffmpegPath = "ffmpeg")
    {
        _runner = runner;
        _ffmpegPath = ffmpegPath;
    }

    /// <summary>
    /// The command for one frame. The concat protocol joins the two files byte for byte, which is
    /// what makes a lone DASH chunk a readable MP4; '|' cannot occur in a Windows path, so it is a
    /// safe separator there.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(
        string initPath, string chunkPath, string outputPath, int width, int height, int quality = 5) => new[]
    {
        "-v", "error",
        "-y",
        "-skip_frame", "nokey",
        "-i", $"concat:{initPath}|{chunkPath}",
        "-frames:v", "1",
        "-vf", string.Create(CultureInfo.InvariantCulture, $"scale={width}:{height}:flags=bilinear"),
        "-q:v", quality.ToString(CultureInfo.InvariantCulture),
        outputPath,
    };

    /// <summary>The JPEG of a chunk's first frame, numbered from 1, or null if it cannot be read.</summary>
    public async Task<byte[]?> ExtractAsync(
        string videoFolder, int chunk, int width, int height, CancellationToken ct = default, int quality = 5)
    {
        IReadOnlyList<string> chunks = DashSegments.Chunks(videoFolder, DashSegments.VideoStream);
        string init = DashSegments.InitPath(videoFolder, DashSegments.VideoStream);
        if (chunk < 1 || chunk > chunks.Count || !File.Exists(init)) return null;

        string temp = Path.Combine(Path.GetTempPath(), $"sclip-frame-{Guid.NewGuid():N}.jpg");
        try
        {
            ProcessResult result = await _runner
                .RunAsync(_ffmpegPath, BuildArguments(init, chunks[chunk - 1], temp, width, height, quality), ct)
                .ConfigureAwait(false);

            return result.Succeeded && File.Exists(temp) && new FileInfo(temp).Length > 0
                ? await File.ReadAllBytesAsync(temp, ct).ConfigureAwait(false)
                : null;
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

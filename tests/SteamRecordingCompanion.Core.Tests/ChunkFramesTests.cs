using SteamRecordingCompanion.Core.Thumbnails;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

public sealed class ChunkFramesTests
{
    [Fact]
    public void A_frame_is_read_from_the_chunk_joined_to_its_init_segment_keyframes_only()
    {
        IReadOnlyList<string> args = ChunkFrames.BuildArguments(
            "v/init-stream0.m4s", "v/chunk-stream0-00004.m4s", "out.jpg", 160, 90);

        Assert.Equal(new[]
        {
            "-v", "error", "-y", "-skip_frame", "nokey",
            "-i", "concat:v/init-stream0.m4s|v/chunk-stream0-00004.m4s",
            "-frames:v", "1", "-vf", "scale=160:90:flags=bilinear", "-q:v", "5", "out.jpg",
        }, args);
    }

    [Fact]
    public void Skipping_to_keyframes_comes_before_the_input_it_applies_to()
    {
        IReadOnlyList<string> args = ChunkFrames.BuildArguments("i", "c", "o", 1, 1);
        Assert.True(args.ToList().IndexOf("-skip_frame") < args.ToList().IndexOf("-i"));
    }
}

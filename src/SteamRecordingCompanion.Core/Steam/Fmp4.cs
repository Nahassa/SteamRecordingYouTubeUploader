using System.Buffers.Binary;

namespace SteamRecordingCompanion.Core.Steam;

/// <summary>
/// Reads the two numbers needed to place a DASH chunk in time, straight from the boxes: the
/// track timescale from the init segment's mdhd, and a chunk's base decode time from its tfdt.
///
/// Steam's chunks keep the recording session's clock - chunk 1 of a real clip trimmed in Steam
/// decodes from 201.044s - and the grid is not a clean multiple of three seconds, so where a
/// chunk starts is read, never worked out from its number.
/// </summary>
public static class Fmp4
{
    /// <summary>The media timescale of the first track. Null when the init segment has none.</summary>
    public static uint? Timescale(ReadOnlySpan<byte> init)
    {
        ReadOnlySpan<byte> mdhd = Find(Find(Find(Find(init, "moov"), "trak"), "mdia"), "mdhd");
        if (mdhd.Length < 4) return null;

        // Full box: version, flags, then creation and modification times of 4 or 8 bytes each.
        int at = 4 + (mdhd[0] == 1 ? 16 : 8);
        return mdhd.Length >= at + 4 ? BinaryPrimitives.ReadUInt32BigEndian(mdhd[at..]) : null;
    }

    /// <summary>A media segment's base decode time, in its track's timescale. Null when it has none.</summary>
    public static ulong? DecodeTime(ReadOnlySpan<byte> chunk)
    {
        ReadOnlySpan<byte> tfdt = Find(Find(Find(chunk, "moof"), "traf"), "tfdt");
        if (tfdt.Length < 8) return null;

        return tfdt[0] == 1
            ? tfdt.Length >= 12 ? BinaryPrimitives.ReadUInt64BigEndian(tfdt[4..]) : null
            : BinaryPrimitives.ReadUInt32BigEndian(tfdt[4..]);
    }

    /// <summary>Where a chunk starts, in seconds of its track's clock.</summary>
    public static double? StartSeconds(string initPath, string chunkPath)
    {
        uint? scale = Timescale(File.ReadAllBytes(initPath));
        if (scale is not > 0) return null;

        // The tfdt sits in the moof at the front; the first few kilobytes always hold it.
        byte[] head = new byte[64 * 1024];
        int read;
        using (FileStream stream = File.OpenRead(chunkPath)) read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);

        return DecodeTime(head.AsSpan(0, read)) is { } time ? (double)time / scale.Value : null;
    }

    /// <summary>The payload of the first box of a type directly inside a span of boxes; empty when there is none.</summary>
    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> data, string type)
    {
        int at = 0;
        while (data.Length - at >= 8)
        {
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            int header = 8;
            if (size == 1)
            {
                if (data.Length - at < 16) break;
                size = BinaryPrimitives.ReadUInt64BigEndian(data[(at + 8)..]);
                header = 16;
            }
            else if (size == 0)
            {
                size = (ulong)(data.Length - at);
            }

            bool match = data[at + 4] == type[0] && data[at + 5] == type[1] && data[at + 6] == type[2] && data[at + 7] == type[3];
            if (size < (ulong)header) break;

            // A box running past what was read is still searchable as far as it goes.
            int end = (ulong)(data.Length - at) < size ? data.Length : at + (int)size;
            if (match) return data[(at + header)..end];

            at = end;
        }

        return ReadOnlySpan<byte>.Empty;
    }
}

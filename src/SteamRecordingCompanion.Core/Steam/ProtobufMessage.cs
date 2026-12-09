namespace SteamRecordingCompanion.Core.Steam;

/// <summary>
/// A protobuf message held as its raw fields, in order, so it can be changed and written back
/// with everything not understood left exactly as it was.
///
/// This exists to write a clip.pb that Steam will take for its own. The layout is inferred,
/// not published, so a writer that rebuilt the file from the fields it knows would drop the
/// ones it does not - and some of those mean something to Steam. Editing in place keeps them:
/// a message parsed and written back unchanged is byte-identical to the input, which the tests
/// check against real files.
/// </summary>
public sealed class ProtobufMessage
{
    /// <summary>One field as it appeared on the wire. Exactly one of the value members is used.</summary>
    public sealed class Field
    {
        public required int Number { get; init; }
        public required WireType Wire { get; init; }

        /// <summary>The value of a varint, or the raw bits of a fixed32 or fixed64.</summary>
        public ulong Value { get; set; }

        /// <summary>The bytes of a length-delimited field.</summary>
        public byte[] Bytes { get; set; } = Array.Empty<byte>();
    }

    public List<Field> Fields { get; } = new();

    /// <summary>Reads a message. Null when the bytes are not a well-formed message.</summary>
    public static ProtobufMessage? Parse(ReadOnlySpan<byte> bytes)
    {
        var message = new ProtobufMessage();
        var reader = new ProtobufReader(bytes);

        while (!reader.AtEnd)
        {
            if (!reader.TryReadTag(out int number, out WireType wire)) return null;

            var field = new Field { Number = number, Wire = wire };
            switch (wire)
            {
                case WireType.Varint:
                    if (!reader.TryReadVarint(out ulong v)) return null;
                    field.Value = v;
                    break;
                case WireType.LengthDelimited:
                    if (!reader.TryReadLengthDelimited(out ReadOnlySpan<byte> block)) return null;
                    field.Bytes = block.ToArray();
                    break;
                case WireType.Fixed64:
                    if (!reader.TryReadFixed(8, out ulong f64)) return null;
                    field.Value = f64;
                    break;
                case WireType.Fixed32:
                    if (!reader.TryReadFixed(4, out ulong f32)) return null;
                    field.Value = f32;
                    break;
                default:
                    return null;
            }

            message.Fields.Add(field);
        }

        return message;
    }

    /// <summary>The first field with this number, or null.</summary>
    public Field? Find(int number) => Fields.FirstOrDefault(f => f.Number == number);

    /// <summary>Sets a varint field in place, or appends it after the last field numbered below it.</summary>
    public void SetVarint(int number, ulong value)
    {
        if (Find(number) is { Wire: WireType.Varint } existing)
        {
            existing.Value = value;
            return;
        }

        Insert(new Field { Number = number, Wire = WireType.Varint, Value = value });
    }

    /// <summary>Sets a string field in place, or adds it in field-number order.</summary>
    public void SetString(int number, string value)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value);
        if (Find(number) is { Wire: WireType.LengthDelimited } existing)
        {
            existing.Bytes = bytes;
            return;
        }

        Insert(new Field { Number = number, Wire = WireType.LengthDelimited, Bytes = bytes });
    }

    /// <summary>
    /// Changes a nested message in place. False when the field is missing or does not parse
    /// as a message, so a caller can refuse rather than write a half-changed file.
    /// </summary>
    public bool Edit(int number, Action<ProtobufMessage> change)
    {
        if (Find(number) is not { Wire: WireType.LengthDelimited } field) return false;
        if (Parse(field.Bytes) is not { } inner) return false;

        change(inner);
        field.Bytes = inner.ToArray();
        return true;
    }

    private void Insert(Field field)
    {
        int at = Fields.FindLastIndex(f => f.Number < field.Number) + 1;
        Fields.Insert(at, field);
    }

    public byte[] ToArray()
    {
        using var stream = new MemoryStream();
        foreach (Field field in Fields)
        {
            WriteVarint(stream, ((ulong)field.Number << 3) | (ulong)field.Wire);
            switch (field.Wire)
            {
                case WireType.Varint:
                    WriteVarint(stream, field.Value);
                    break;
                case WireType.LengthDelimited:
                    WriteVarint(stream, (ulong)field.Bytes.Length);
                    stream.Write(field.Bytes);
                    break;
                case WireType.Fixed64:
                    for (int i = 0; i < 8; i++) stream.WriteByte((byte)(field.Value >> (8 * i)));
                    break;
                case WireType.Fixed32:
                    for (int i = 0; i < 4; i++) stream.WriteByte((byte)(field.Value >> (8 * i)));
                    break;
            }
        }

        return stream.ToArray();
    }

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }

        stream.WriteByte((byte)value);
    }
}

namespace BBSFW.Portable;

// Wire format mirrors src/firmware/extcom.c. Every frame includes an additive
// checksum, including write acknowledgements and voltage calibration responses.
public sealed class Protocol
{
    private readonly List<byte> buffer = new();
    public static byte[] Frame(params byte[] bytes) => [.. bytes, unchecked((byte)bytes.Sum(x => x))];

    public IEnumerable<byte[]> Feed(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) buffer.Add(value);
        var frames = new List<byte[]>();
        while (buffer.Count > 0)
        {
            int length = Length();
            if (length == 0) break;
            if (length < 0 || (buffer.Count >= length &&
                unchecked((byte)buffer.Take(length - 1).Sum(x => x)) != buffer[length - 1]))
            {
                buffer.RemoveAt(0);
                continue;
            }
            if (buffer.Count < length) break;
            frames.Add(buffer.Take(length).ToArray());
            buffer.RemoveRange(0, length);
        }
        return frames;
    }

    private int Length()
    {
        if (buffer[0] == 0xee) return 3;
        if (buffer[0] == 0xed) return 5;
        if (buffer[0] is not (1 or 2)) return -1;
        if (buffer.Count < 2) return 0;
        if (buffer[0] == 2)
            return buffer[1] switch { 0xf0 or 0xf1 or 0xf2 => 4, 0xf3 => 5, _ => -1 };
        if (buffer[1] == 1)
        {
            if (buffer.Count < 5) return 0;
            return buffer[2] > 1 || buffer[3] > 0 ? 8 : 7;
        }
        if (buffer[1] == 2) return 4;
        if (buffer[1] != 3) return -1;
        if (buffer.Count < 4) return 0;
        int size = Model.Configuration.GetByteSize(buffer[2]);
        return size == 0 || buffer[3] != size ? -1 : size + 5;
    }
}

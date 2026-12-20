using System.Buffers.Binary;
using System.Text;

namespace Wino.Mail.Translation.Marian;

/// <summary>Element types of the Marian binary format (marian-dev src/common/types.h).</summary>
internal enum MarianType : ulong
{
    Int8 = 0x0101,
    Int16 = 0x0102,
    Int32 = 0x0104,
    Int64 = 0x0108,
    UInt8 = 0x0201,
    UInt16 = 0x0202,
    UInt32 = 0x0204,
    UInt64 = 0x0208,
    Float16 = 0x0402,
    Float32 = 0x0404,
    Float64 = 0x0408,
    IntGemm8 = 0x4101,
    IntGemm16 = 0x4102,
}

internal sealed record MarianItem(string Name, MarianType Type, int[] Shape, long Offset, long Length)
{
    public long Elements { get; } = Count(Shape);

    public int Rows => (int)(Elements / Shape[^1]);

    public int Cols => Shape[^1];

    private static long Count(int[] shape)
    {
        long n = 1;
        foreach (var d in shape)
            n *= d;
        return n;
    }
}

/// <summary>
/// Reads a Marian ".bin" model: version 1, item headers (name length, type, shape length, data length),
/// the names, the shapes, a padding length, then the data of every item in order. Every size is checked against the
/// file, so a damaged file gives an <see cref="InvalidDataException"/> and never a read outside it.
/// </summary>
internal static class MarianFile
{
    private const ulong BinaryFileVersion = 1;
    private const int HeaderSize = 32;

    public static Dictionary<string, MarianItem> ReadIndex(ReadOnlySpan<byte> file)
    {
        var pos = 0;
        ulong ReadU64(ReadOnlySpan<byte> f)
        {
            if (pos > f.Length - 8)
                throw new InvalidDataException("The Marian model header is truncated.");
            var v = BinaryPrimitives.ReadUInt64LittleEndian(f[pos..]);
            pos += 8;
            return v;
        }

        if (ReadU64(file) != BinaryFileVersion)
            throw new InvalidDataException("Unsupported Marian binary version.");

        var count = ReadU64(file);
        if (count == 0 || count > (ulong)(file.Length / HeaderSize))
            throw new InvalidDataException("The Marian model has an impossible item count.");
        var headers = new (int NameLength, MarianType Type, int ShapeLength, long DataLength)[count];
        for (var i = 0; i < headers.Length; i++)
        {
            var (name, type, shape, data) = (ReadU64(file), ReadU64(file), ReadU64(file), ReadU64(file));
            if (name is 0 or > 4096 || shape is 0 or > 8 || data > (ulong)file.Length)
                throw new InvalidDataException($"The Marian model has a damaged header for item {i}.");
            headers[i] = ((int)name, (MarianType)type, (int)shape, (long)data);
        }

        var names = new string[headers.Length];
        for (var i = 0; i < headers.Length; i++)
        {
            if (pos > file.Length - headers[i].NameLength)
                throw new InvalidDataException("The Marian model names are truncated.");
            names[i] = Encoding.UTF8.GetString(file.Slice(pos, headers[i].NameLength - 1));
            pos += headers[i].NameLength;
        }

        var shapes = new int[headers.Length][];
        for (var i = 0; i < headers.Length; i++)
        {
            shapes[i] = new int[headers[i].ShapeLength];
            for (var d = 0; d < shapes[i].Length; d++, pos += 4)
            {
                if (pos > file.Length - 4)
                    throw new InvalidDataException("The Marian model shapes are truncated.");
                shapes[i][d] = BinaryPrimitives.ReadInt32LittleEndian(file[pos..]);
            }
        }

        var padding = ReadU64(file);
        if (padding > (ulong)file.Length)
            throw new InvalidDataException("The Marian model has a damaged padding.");
        var offset = pos + (long)padding;
        var items = new Dictionary<string, MarianItem>(headers.Length, StringComparer.Ordinal);
        for (var i = 0; i < headers.Length; i++)
        {
            var (_, type, _, length) = headers[i];
            if (offset + length > file.Length)
                throw new InvalidDataException($"Item {names[i]} runs past the end of the file.");
            if (RequiredBytes(type, shapes[i]) is not { } required || required > length)
                throw new InvalidDataException($"The shape of {names[i]} does not match its {length} bytes.");
            if (!items.TryAdd(names[i], new MarianItem(names[i], type, shapes[i], offset, length)))
                throw new InvalidDataException($"Item {names[i]} appears twice.");
            offset += length;
        }

        return items;
    }

    // Bytes the shape needs: elements times element size, plus the float quantization multiplier after intgemm data.
    private static long? RequiredBytes(MarianType type, int[] shape)
    {
        long elements = 1;
        foreach (var d in shape)
        {
            if (d <= 0 || elements > int.MaxValue / d)
                return null;
            elements *= d;
        }

        var size = (long)type & 0xFF;
        if (size is not (1 or 2 or 4 or 8))
            return null;
        return elements * size + (type is MarianType.IntGemm8 or MarianType.IntGemm16 ? 4 : 0);
    }
}

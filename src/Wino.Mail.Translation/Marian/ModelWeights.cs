using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Wino.Mail.Translation.Marian;

/// <summary>An int8 weight matrix: one row of <see cref="Inner"/> values per output, and its quantization data.</summary>
internal sealed unsafe class Int8Matrix(sbyte* data, int outputs, int inner, float quantMultB, float quantMultA, float[] bias)
{
    public int Outputs { get; } = outputs;

    public int Inner { get; } = inner;

    /// <summary>Activations are multiplied by this before rounding to int8 (the precomputed "alpha").</summary>
    public float QuantMultA { get; } = quantMultA;

    public float Unquant { get; } = 1f / (quantMultA * quantMultB);

    public float[] Bias { get; } = bias;

    public int[] RowSums { get; } = ComputeRowSums(data, outputs, inner);

    public ReadOnlySpan<sbyte> Data => new(data, Outputs * Inner);

    private static int[] ComputeRowSums(sbyte* data, int outputs, int inner)
    {
        var sums = new int[outputs];
        for (var r = 0; r < outputs; r++)
        {
            var sum = 0;
            for (var i = 0; i < inner; i++)
            {
                var v = data[(long)r * inner + i];
                if (v == -128)
                    throw new InvalidDataException("Int8 weights must lie in [-127, 127].");
                sum += v;
            }

            sums[r] = sum;
        }

        return sums;
    }
}

/// <summary>The tensors of a Marian model, read once into one native block that <see cref="Dispose"/> frees.</summary>
internal sealed unsafe class ModelWeights : IDisposable
{
    private byte* _buffer;
    private readonly long _length;

    public IReadOnlyDictionary<string, MarianItem> Items { get; }

    public long SizeInBytes => _length;

    public ModelWeights(string path)
    {
        using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        _length = RandomAccess.GetLength(handle);
        _buffer = (byte*)NativeMemory.AlignedAlloc((nuint)_length, 64);
        try
        {
            long read = 0;
            while (read < _length)
            {
                var chunk = (int)Math.Min(1 << 26, _length - read);
                var n = RandomAccess.Read(handle, new Span<byte>(_buffer + read, chunk), read);
                if (n <= 0)
                    throw new EndOfStreamException();
                read += n;
            }

            Items = MarianFile.ReadIndex(new ReadOnlySpan<byte>(_buffer, checked((int)_length)));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string Text(string name)
    {
        var item = Get(name);
        return System.Text.Encoding.UTF8.GetString(Pointer(item), (int)item.Length).TrimEnd('\0');
    }

    public float Scalar(string name) => Floats(name)[0];

    public float[] Floats(string name)
    {
        var item = Get(name);
        if (item.Type != MarianType.Float32)
            throw new InvalidDataException($"{name} is {item.Type}, expected float32.");
        return new ReadOnlySpan<float>(Pointer(item), checked((int)item.Elements)).ToArray();
    }

    /// <summary>
    /// An intgemm8 weight of shape [inner, outputs]: the file stores it transposed (outputs rows of inner values)
    /// followed by its float quantization multiplier.
    /// </summary>
    public Int8Matrix Matrix(string name, float quantMultA, float[]? bias)
    {
        var item = Int8Item(name);
        var p = Pointer(item);
        return new Int8Matrix((sbyte*)p, item.Cols, item.Rows, *(float*)(p + item.Elements), quantMultA, CheckBias(name, bias, item.Cols));
    }

    /// <summary>An intgemm8 embedding of shape [vocabulary, dim], stored row by row without transposition.</summary>
    public Int8Matrix Embedding(string name, float quantMultA, float[] bias)
    {
        var item = Int8Item(name);
        var p = Pointer(item);
        return new Int8Matrix((sbyte*)p, item.Rows, item.Cols, *(float*)(p + item.Elements), quantMultA, CheckBias(name, bias, item.Rows));
    }

    private MarianItem Int8Item(string name)
    {
        var item = Get(name);
        if (item.Type != MarianType.IntGemm8 || item.Shape.Length != 2)
            throw new InvalidDataException($"{name} is {item.Type} of rank {item.Shape.Length}, expected a 2-D intgemm8 matrix.");
        return item;
    }

    private static float[] CheckBias(string name, float[]? bias, int outputs)
    {
        bias ??= new float[outputs];
        return bias.Length == outputs ? bias : throw new InvalidDataException($"The bias of {name} has {bias.Length} values for {outputs} outputs.");
    }

    public bool IsDisposed => _buffer == null;

    private MarianItem Get(string name)
        => Items.TryGetValue(name, out var item) ? item : throw new InvalidDataException($"The model has no tensor {name}.");

    private byte* Pointer(MarianItem item)
    {
        ObjectDisposedException.ThrowIf(_buffer == null, this);
        return _buffer + item.Offset;
    }

    public void Dispose()
    {
        if (_buffer != null)
        {
            NativeMemory.AlignedFree(_buffer);
            _buffer = null;
        }
    }
}

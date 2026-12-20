namespace Wino.Mail.Translation.Kernels;

/// <summary>Small float operations, written as plain loops so every kernel level shares them exactly.</summary>
internal static class FloatOps
{
    public static void LayerNorm(Span<float> x, int rows, ReadOnlySpan<float> gamma, ReadOnlySpan<float> beta, float eps = 1e-6f)
    {
        var dim = gamma.Length;
        for (var r = 0; r < rows; r++)
        {
            var row = x.Slice(r * dim, dim);
            var mean = 0f;
            foreach (var v in row)
                mean += v;
            mean /= dim;
            var sq = 0f;
            foreach (var v in row)
                sq += (v - mean) * (v - mean);
            var inv = 1f / MathF.Sqrt(sq / dim + eps);
            for (var i = 0; i < dim; i++)
                row[i] = gamma[i] * (row[i] - mean) * inv + beta[i];
        }
    }

    public static void AddInPlace(Span<float> x, ReadOnlySpan<float> y)
    {
        for (var i = 0; i < x.Length; i++)
            x[i] += y[i];
    }

    public static void Relu(Span<float> x)
    {
        for (var i = 0; i < x.Length; i++)
            x[i] = MathF.Max(0f, x[i]);
    }

    public static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-x));

    public static void SoftmaxInPlace(Span<float> x)
    {
        var max = float.NegativeInfinity;
        foreach (var v in x)
            max = MathF.Max(max, v);
        var sum = 0f;
        for (var i = 0; i < x.Length; i++)
        {
            x[i] = MathF.Exp(x[i] - max);
            sum += x[i];
        }

        var inv = 1f / sum;
        for (var i = 0; i < x.Length; i++)
            x[i] *= inv;
    }

    public static void LogSoftmaxInPlace(Span<float> x)
    {
        var max = float.NegativeInfinity;
        foreach (var v in x)
            max = MathF.Max(max, v);
        var sum = 0f;
        foreach (var v in x)
            sum += MathF.Exp(v - max);
        var log = max + MathF.Log(sum);
        for (var i = 0; i < x.Length; i++)
            x[i] -= log;
    }

    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    /// <summary>Sinusoidal position signal: sines in the first half, cosines in the second (marian-dev node_initializers).</summary>
    public static void AddPositionSignal(Span<float> x, int position)
    {
        var half = x.Length / 2;
        var increment = MathF.Log(10000f) / (half - 1f);
        for (var i = 0; i < half; i++)
        {
            var v = position * MathF.Exp(i * -increment);
            x[i] += MathF.Sin(v);
            x[half + i] += MathF.Cos(v);
        }
    }
}

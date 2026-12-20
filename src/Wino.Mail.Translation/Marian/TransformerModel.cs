using System.Buffers;
using Wino.Mail.Translation.Kernels;

namespace Wino.Mail.Translation.Marian;

/// <summary>
/// The Firefox Translations student architecture, as marian-dev builds it (src/models/transformer.h, src/rnn/cells.h):
/// a post-norm transformer encoder ("dan"), a decoder whose self-attention is an SSRU cell, cross-attention,
/// ReLU feed-forward layers, and an output layer tied to the int8 embedding. All matrix products are int8 with the
/// precomputed activation multipliers ("alphas") stored in the model.
/// </summary>
internal sealed class TransformerModel : IDisposable
{
    private readonly ModelWeights _weights;
    private readonly EncoderLayer[] _encoder;
    private readonly DecoderLayer[] _decoder;
    private readonly float _embeddingScale;

    public int Dim { get; }

    public int Heads { get; }

    public Int8Matrix Embedding { get; }

    public KernelLevel Level { get; set; } = Int8Kernels.Best;

    public long SizeInBytes => _weights.SizeInBytes;

    public TransformerModel(string path)
    {
        _weights = new ModelWeights(path);
        try
        {
            var config = ParseYaml(_weights.Text("special:model.yml"));
            Require(config, "type", "transformer");
            Require(config, "transformer-decoder-autoreg", "rnn");
            Require(config, "dec-cell", "ssru");
            Require(config, "transformer-preprocess", "");
            Require(config, "transformer-postprocess", "dan");
            Require(config, "transformer-ffn-activation", "relu");
            Require(config, "transformer-ffn-depth", "2");
            Require(config, "tied-embeddings-all", "true");
            Require(config, "transformer-train-position-embeddings", "false");
            Dim = int.Parse(config["dim-emb"]);
            Heads = int.Parse(config["transformer-heads"]);
            _embeddingScale = MathF.Sqrt(Dim);

            _encoder = new EncoderLayer[int.Parse(config["enc-depth"])];
            for (var i = 0; i < _encoder.Length; i++)
                _encoder[i] = new EncoderLayer(Attention($"encoder_l{i + 1}_self"), FeedForward($"encoder_l{i + 1}_ffn"));

            _decoder = new DecoderLayer[int.Parse(config["dec-depth"])];
            for (var i = 0; i < _decoder.Length; i++)
            {
                var p = $"decoder_l{i + 1}_rnn";
                var rnn = new Ssru(
                    Linear($"{p}_W", null),
                    Linear($"{p}_Wf", $"{p}_bf"),
                    _weights.Floats($"{p}_ffn_ln_scale"),
                    _weights.Floats($"{p}_ffn_ln_bias"));
                _decoder[i] = new DecoderLayer(rnn, Attention($"decoder_l{i + 1}_context"), FeedForward($"decoder_l{i + 1}_ffn"));
            }

            Embedding = _weights.Embedding("Wemb", _weights.Scalar("none_QuantMultA"), _weights.Floats("decoder_ff_logit_out_b"));
            if (Embedding.Inner != Dim)
                throw new InvalidDataException("Embedding size does not match dim-emb.");
            CheckShapes();
        }
        catch
        {
            _weights.Dispose();
            throw;
        }
    }

    // Every product must fit the buffers sized from dim-emb and the first feed-forward layer.
    private void CheckShapes()
    {
        var hidden = _encoder.Length > 0 ? _encoder[0].Ffn.W1.Outputs : 0;
        if (_encoder.Length == 0 || _decoder.Length == 0 || Dim <= 0 || Heads <= 0 || Dim % Heads != 0 || Embedding.Inner != Dim)
            throw new InvalidDataException("The model configuration does not match its tensors.");
        foreach (var (attention, ffn) in _encoder.Select(static l => (l.Self, l.Ffn)).Concat(_decoder.Select(static l => (l.Context, l.Ffn))))
        {
            Check(attention.Wq, Dim, Dim);
            Check(attention.Wk, Dim, Dim);
            Check(attention.Wv, Dim, Dim);
            Check(attention.Wo, Dim, Dim);
            Check(ffn.W1, Dim, hidden);
            Check(ffn.W2, hidden, Dim);
            CheckNorm(attention.LnScale, attention.LnBias);
            CheckNorm(ffn.LnScale, ffn.LnBias);
        }

        foreach (var layer in _decoder)
        {
            Check(layer.Rnn.W, Dim, Dim);
            Check(layer.Rnn.Wf, Dim, Dim);
            CheckNorm(layer.Rnn.LnScale, layer.Rnn.LnBias);
        }

        void Check(Int8Matrix m, int inner, int outputs)
        {
            if (m.Inner != inner || m.Outputs != outputs)
                throw new InvalidDataException($"A weight matrix is {m.Inner}x{m.Outputs}, expected {inner}x{outputs}.");
        }

        void CheckNorm(float[] scale, float[] bias)
        {
            if (scale.Length != Dim || bias.Length != Dim)
                throw new InvalidDataException("A layer normalization does not match dim-emb.");
        }
    }

    public int DecoderDepth => _decoder.Length;

    /// <summary>Buffers for decoder steps of up to <paramref name="rows"/> hypotheses over <paramref name="vocabulary"/> words.</summary>
    public Workspace CreateWorkspace(int rows, int sourceLength, int vocabulary)
        => new(rows, Dim, _decoder[0].Ffn.W1.Outputs, sourceLength, vocabulary);

    /// <summary>Encodes a source sentence and prepares the cross-attention keys and values of every decoder layer.</summary>
    public EncoderOutput Encode(ReadOnlySpan<int> tokens)
    {
        ObjectDisposedException.ThrowIf(_weights.IsDisposed, this);
        var s = tokens.Length;
        using var ws = new Workspace(s, Dim, _encoder[0].Ffn.W1.Outputs, s, 0);
        var x = ws.X;
        for (var t = 0; t < s; t++)
        {
            var row = x.AsSpan(t * Dim, Dim);
            EmbedInto(tokens[t], row);
            FloatOps.AddPositionSignal(row, t);
        }

        foreach (var layer in _encoder)
        {
            Linear(layer.Self.Wq, x, s, ws.A, ws);
            Linear(layer.Self.Wk, x, s, ws.B, ws);
            Linear(layer.Self.Wv, x, s, ws.C, ws);
            MultiHead(ws.A, s, ws.B, ws.C, s, ws.D, ws.Weights, default);
            PostProcess(layer.Self.Wo, ws.D, s, layer.Self.LnScale, layer.Self.LnBias, ws);
            FeedForward(layer.Ffn, s, ws);
        }

        var keys = new float[_decoder.Length][];
        var values = new float[_decoder.Length][];
        for (var l = 0; l < _decoder.Length; l++)
        {
            keys[l] = ArrayPool<float>.Shared.Rent(s * Dim);
            values[l] = ArrayPool<float>.Shared.Rent(s * Dim);
            Linear(_decoder[l].Context.Wk, x, s, keys[l], ws);
            Linear(_decoder[l].Context.Wv, x, s, values[l], ws);
        }

        return new EncoderOutput(s, keys, values);
    }

    /// <summary>
    /// One decoder step for <paramref name="previous"/>.Length hypotheses (-1 = start). <paramref name="cells"/> holds
    /// the SSRU cell states ([layer][row * dim]) and is updated. Writes log-probabilities over
    /// <paramref name="vocabulary"/> and the alignment (first head of the last cross-attention) over the source.
    /// </summary>
    public void Step(
        Workspace ws, EncoderOutput source, ReadOnlySpan<int> previous, int position, float[][] cells,
        ReadOnlySpan<int> vocabulary, Span<float> logProbs, Span<float> alignment)
    {
        ObjectDisposedException.ThrowIf(_weights.IsDisposed, this);
        var rows = previous.Length;
        var x = ws.X;
        for (var r = 0; r < rows; r++)
        {
            var row = x.AsSpan(r * Dim, Dim);
            if (previous[r] >= 0)
                EmbedInto(previous[r], row);
            else
                row.Clear();
            FloatOps.AddPositionSignal(row, position);
        }

        for (var l = 0; l < _decoder.Length; l++)
        {
            var layer = _decoder[l];

            // SSRU: c = sigmoid(f) * c + (1 - sigmoid(f)) * xW, output relu(c), then residual and layer norm.
            Linear(layer.Rnn.W, x, rows, ws.A, ws);
            Linear(layer.Rnn.Wf, x, rows, ws.B, ws);
            var cell = cells[l];
            for (var i = 0; i < rows * Dim; i++)
            {
                var gate = FloatOps.Sigmoid(ws.B[i]);
                cell[i] = gate * cell[i] + (1f - gate) * ws.A[i];
                x[i] += MathF.Max(0f, cell[i]);
            }

            FloatOps.LayerNorm(x.AsSpan(0, rows * Dim), rows, layer.Rnn.LnScale, layer.Rnn.LnBias);

            Linear(layer.Context.Wq, x, rows, ws.A, ws);
            MultiHead(ws.A, rows, source.Keys[l], source.Values[l], source.Length, ws.D, ws.Weights, l == _decoder.Length - 1 ? alignment : default);
            PostProcess(layer.Context.Wo, ws.D, rows, layer.Context.LnScale, layer.Context.LnBias, ws);
            FeedForward(layer.Ffn, rows, ws);
        }

        var n = vocabulary.Length;
        var aq = ws.OutputStates.AsSpan(0, rows * Dim);
        Int8Kernels.Quantize(x.AsSpan(0, rows * Dim), Embedding.QuantMultA, aq);
        Int8Kernels.MatMul(aq, rows, Dim, Embedding.Data, Embedding.RowSums, vocabulary, n, Embedding.Unquant, Embedding.Bias, logProbs, Level);
        for (var r = 0; r < rows; r++)
            FloatOps.LogSoftmaxInPlace(logProbs.Slice(r * n, n));
    }

    /// <summary>
    /// For each decision (a row of <paramref name="states"/>, as <see cref="Workspace.OutputStates"/> holds it after a
    /// step), the word not in <paramref name="skip"/> that the whole vocabulary would have preferred to
    /// <paramref name="chosen"/> (the lowest index on ties, as the search picks), or -1. Each embedding row is read once
    /// for all decisions.
    /// </summary>
    public void PreferredWords(ReadOnlySpan<sbyte> states, ReadOnlySpan<int> chosen, ReadOnlySpan<bool> skip, Span<int> preferred)
    {
        ObjectDisposedException.ThrowIf(_weights.IsDisposed, this);
        var e = Embedding;
        var decisions = chosen.Length;
        var thresholds = new float[decisions];
        for (var t = 0; t < decisions; t++)
        {
            var c = chosen[t];
            thresholds[t] = Int8Kernels.Dot(states.Slice(t * Dim, Dim), e.Data.Slice(c * Dim, Dim), e.RowSums[c], Level) * e.Unquant + e.Bias[c];
            preferred[t] = -1;
        }

        for (var j = 0; j < e.Outputs; j++)
        {
            if (skip[j])
                continue;
            var row = e.Data.Slice(j * Dim, Dim);
            for (var t = 0; t < decisions; t++)
            {
                var value = Int8Kernels.Dot(states.Slice(t * Dim, Dim), row, e.RowSums[j], Level) * e.Unquant + e.Bias[j];
                if (value > thresholds[t] || (value == thresholds[t] && preferred[t] < 0 && j < chosen[t]))
                    (preferred[t], thresholds[t]) = (j, value);
            }
        }
    }

    private void EmbedInto(int token, Span<float> row)
    {
        var e = Embedding.Data.Slice(token * Dim, Dim);
        var scale = _embeddingScale * Embedding.Unquant * Embedding.QuantMultA; // sqrt(dim) / quantMultB
        for (var i = 0; i < Dim; i++)
            row[i] = e[i] * scale;
    }

    // q: [rows, dim]; k, v: [length, dim]. Alignment receives the first head's weights for each row.
    private void MultiHead(float[] q, int rows, float[] k, float[] v, int length, float[] output, float[] scores, Span<float> alignment)
    {
        var dk = Dim / Heads;
        var scale = 1f / MathF.Sqrt(dk);
        var weights = scores.AsSpan(0, length);
        for (var r = 0; r < rows; r++)
        {
            for (var h = 0; h < Heads; h++)
            {
                var qh = q.AsSpan(r * Dim + h * dk, dk);
                for (var j = 0; j < length; j++)
                    weights[j] = FloatOps.Dot(qh, k.AsSpan(j * Dim + h * dk, dk)) * scale;
                FloatOps.SoftmaxInPlace(weights);
                if (h == 0 && !alignment.IsEmpty)
                    weights.CopyTo(alignment.Slice(r * length, length));
                var o = output.AsSpan(r * Dim + h * dk, dk);
                o.Clear();
                for (var j = 0; j < length; j++)
                {
                    var w = weights[j];
                    var vj = v.AsSpan(j * Dim + h * dk, dk);
                    for (var d = 0; d < dk; d++)
                        o[d] += w * vj[d];
                }
            }
        }
    }

    // x = LayerNorm(x + context * Wo + bo)
    private void PostProcess(Int8Matrix wo, float[] context, int rows, float[] scale, float[] bias, Workspace ws)
    {
        var x = ws.X.AsSpan(0, rows * Dim);
        Linear(wo, context, rows, ws.A, ws);
        FloatOps.AddInPlace(x, ws.A.AsSpan(0, rows * Dim));
        FloatOps.LayerNorm(x, rows, scale, bias);
    }

    // x = LayerNorm(x + relu(x * W1 + b1) * W2 + b2)
    private void FeedForward(FeedForwardWeights ffn, int rows, Workspace ws)
    {
        var x = ws.X.AsSpan(0, rows * Dim);
        var hidden = ws.Hidden.AsSpan(0, rows * ffn.W1.Outputs);
        Linear(ffn.W1, x, rows, hidden, ws);
        FloatOps.Relu(hidden);
        Linear(ffn.W2, hidden, rows, ws.A, ws);
        FloatOps.AddInPlace(x, ws.A.AsSpan(0, rows * Dim));
        FloatOps.LayerNorm(x, rows, ffn.LnScale, ffn.LnBias);
    }

    private void Linear(Int8Matrix w, ReadOnlySpan<float> x, int rows, Span<float> y, Workspace ws)
    {
        var aq = ws.Quantized.AsSpan(0, rows * w.Inner);
        Int8Kernels.Quantize(x[..(rows * w.Inner)], w.QuantMultA, aq);
        Int8Kernels.MatMul(aq, rows, w.Inner, w.Data, w.RowSums, default, w.Outputs, w.Unquant, w.Bias, y, Level);
    }

    private AttentionWeights Attention(string p) => new(
        Linear($"{p}_Wq", $"{p}_bq"), Linear($"{p}_Wk", $"{p}_bk"), Linear($"{p}_Wv", $"{p}_bv"), Linear($"{p}_Wo", $"{p}_bo"),
        _weights.Floats($"{p}_Wo_ln_scale"), _weights.Floats($"{p}_Wo_ln_bias"));

    private FeedForwardWeights FeedForward(string p) => new(
        Linear($"{p}_W1", $"{p}_b1"), Linear($"{p}_W2", $"{p}_b2"),
        _weights.Floats($"{p}_ffn_ln_scale"), _weights.Floats($"{p}_ffn_ln_bias"));

    private Int8Matrix Linear(string name, string? bias)
        => _weights.Matrix(name, _weights.Scalar(name + "_QuantMultA"), bias is null ? null : _weights.Floats(bias));

    private static Dictionary<string, string> ParseYaml(string yaml)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || char.IsWhiteSpace(line[0]))
                continue;
            var colon = line.IndexOf(':');
            if (colon > 0)
                values[line[..colon]] = line[(colon + 1)..].Trim().Trim('"');
        }

        return values;
    }

    private static void Require(Dictionary<string, string> config, string key, string expected)
    {
        if (!config.TryGetValue(key, out var value) || value != expected)
            throw new NotSupportedException($"Unsupported model: {key} is '{value}', expected '{expected}'.");
    }

    public void Dispose() => _weights.Dispose();

    private sealed record AttentionWeights(Int8Matrix Wq, Int8Matrix Wk, Int8Matrix Wv, Int8Matrix Wo, float[] LnScale, float[] LnBias);

    private sealed record FeedForwardWeights(Int8Matrix W1, Int8Matrix W2, float[] LnScale, float[] LnBias);

    private sealed record Ssru(Int8Matrix W, Int8Matrix Wf, float[] LnScale, float[] LnBias);

    private sealed record EncoderLayer(AttentionWeights Self, FeedForwardWeights Ffn);

    private sealed record DecoderLayer(Ssru Rnn, AttentionWeights Context, FeedForwardWeights Ffn);
}

/// <summary>The encoded source: its length and the cross-attention keys and values of each decoder layer (pooled arrays).</summary>
internal sealed class EncoderOutput(int length, float[][] keys, float[][] values) : IDisposable
{
    public int Length { get; } = length;

    internal float[][] Keys { get; } = keys;

    internal float[][] Values { get; } = values;

    public void Dispose()
    {
        foreach (var array in Keys.Concat(Values))
            ArrayPool<float>.Shared.Return(array);
    }
}

/// <summary>
/// Buffers for one sentence, rented from the shared array pool so that sentences do not allocate them again; they
/// may be longer than asked and hold old values, and every user writes before it reads.
/// </summary>
internal sealed class Workspace(int rows, int dim, int ffn, int sourceLength, int vocabulary) : IDisposable
{
    internal float[] X { get; } = ArrayPool<float>.Shared.Rent(rows * dim);

    internal float[] A { get; } = ArrayPool<float>.Shared.Rent(rows * dim);

    internal float[] B { get; } = ArrayPool<float>.Shared.Rent(rows * dim);

    internal float[] C { get; } = ArrayPool<float>.Shared.Rent(rows * dim);

    internal float[] D { get; } = ArrayPool<float>.Shared.Rent(rows * dim);

    internal float[] Hidden { get; } = ArrayPool<float>.Shared.Rent(rows * ffn);

    internal sbyte[] Quantized { get; } = ArrayPool<sbyte>.Shared.Rent(rows * Math.Max(dim, ffn));

    /// <summary>The quantized decoder outputs of the last step, one row of dim values per hypothesis.</summary>
    public sbyte[] OutputStates { get; } = ArrayPool<sbyte>.Shared.Rent(rows * dim);

    internal float[] Weights { get; } = ArrayPool<float>.Shared.Rent(sourceLength);

    public float[] LogProbs { get; } = ArrayPool<float>.Shared.Rent(Math.Max(1, rows * vocabulary));

    public float[] Alignment { get; } = ArrayPool<float>.Shared.Rent(rows * sourceLength);

    public void Dispose()
    {
        foreach (var array in (ReadOnlySpan<float[]>)[X, A, B, C, D, Hidden, Weights, LogProbs, Alignment])
            ArrayPool<float>.Shared.Return(array);
        ArrayPool<sbyte>.Shared.Return(Quantized);
        ArrayPool<sbyte>.Shared.Return(OutputStates);
    }
}

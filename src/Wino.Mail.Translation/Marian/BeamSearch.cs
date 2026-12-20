namespace Wino.Mail.Translation.Marian;

/// <summary>
/// A translated sentence: target ids (without end of sentence), per target id its weights over source ids, and the
/// quantized decoder output of every decision (one more than the ids when the sentence ended), dim values each.
/// </summary>
internal sealed record SentenceTranslation(int[] Target, float[][] Alignment, sbyte[] States);

/// <summary>Greedy (beam 1) or small beam search; finished hypotheses are compared by score per token, as Marian's normalize=1.</summary>
internal static class BeamSearch
{
    public static SentenceTranslation Translate(
        TransformerModel model, ReadOnlySpan<int> source, int[] vocabulary, int endOfSentence, int unknown,
        int beamSize, float maxLengthFactor, CancellationToken cancellationToken)
    {
        using var encoded = model.Encode(source);
        var s = encoded.Length;
        var dim = model.Dim;
        var maxLength = (int)(source.Length * maxLengthFactor) + 4;
        var n = vocabulary.Length;
        var unknownColumn = Array.BinarySearch(vocabulary, unknown);
        using var ws = model.CreateWorkspace(beamSize, s, n);
        var cells = NewCells(model, beamSize);
        var nextCells = NewCells(model, beamSize);
        var previous = new int[beamSize];

        var beam = new List<Hypothesis> { new(null, -1, null, null, 0f, 0) };
        var next = new List<Hypothesis>(beamSize);
        var finished = new List<Hypothesis>();
        var candidates = new List<(int Row, int Column, float Score)>(beamSize * beamSize);
        for (var step = 0; step < maxLength && beam.Count > 0; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = beam.Count;
            for (var r = 0; r < rows; r++)
                previous[r] = beam[r].Token;
            model.Step(ws, encoded, previous.AsSpan(0, rows), step, cells, vocabulary, ws.LogProbs, ws.Alignment);
            if (unknownColumn >= 0)
                for (var r = 0; r < rows; r++)
                    ws.LogProbs[r * n + unknownColumn] = float.NegativeInfinity;

            candidates.Clear();
            for (var r = 0; r < rows; r++)
                AddTopK(ws.LogProbs.AsSpan(r * n, n), beamSize, r, beam[r].Score, candidates);
            candidates.Sort(static (a, b) => b.Score.CompareTo(a.Score));

            next.Clear();
            foreach (var (row, column, score) in candidates)
            {
                if (next.Count + finished.Count >= beamSize)
                    break;
                var token = vocabulary[column];
                var child = new Hypothesis(
                    beam[row], token, ws.Alignment.AsSpan(row * s, s).ToArray(), ws.OutputStates.AsSpan(row * dim, dim).ToArray(), score, step + 1);
                if (token == endOfSentence || step == maxLength - 1)
                {
                    finished.Add(child);
                    continue;
                }

                for (var l = 0; l < cells.Length; l++)
                    cells[l].AsSpan(row * dim, dim).CopyTo(nextCells[l].AsSpan(next.Count * dim));
                next.Add(child);
            }

            (cells, nextCells) = (nextCells, cells);
            (beam, next) = (next, beam);
        }

        finished.AddRange(beam);
        var best = finished.MaxBy(static h => h.Score / Math.Max(1, h.Length))!;
        var states = new sbyte[best.Length * dim];
        var tokens = new List<int>(best.Length);
        var alignments = new List<float[]>(best.Length);
        for (var h = best; h.Parent is not null; h = h.Parent)
        {
            h.State!.CopyTo(states.AsSpan((h.Length - 1) * dim));
            if (h.Token == endOfSentence)
                continue;
            tokens.Add(h.Token);
            alignments.Add(h.Alignment!);
        }

        tokens.Reverse();
        alignments.Reverse();
        return new SentenceTranslation([.. tokens], [.. alignments], states);
    }

    /// <summary>Log-probability of <paramref name="target"/> (then end of sentence) as the translation of <paramref name="source"/>, over <paramref name="vocabulary"/>.</summary>
    public static float Score(TransformerModel model, ReadOnlySpan<int> source, ReadOnlySpan<int> target, int[] vocabulary, int endOfSentence)
    {
        using var encoded = model.Encode(source);
        using var ws = model.CreateWorkspace(1, encoded.Length, vocabulary.Length);
        var cells = NewCells(model, 1);
        var score = 0f;
        var previous = -1;
        for (var step = 0; step <= target.Length; step++)
        {
            model.Step(ws, encoded, [previous], step, cells, vocabulary, ws.LogProbs, ws.Alignment);
            previous = step < target.Length ? target[step] : endOfSentence;
            score += ws.LogProbs[Array.BinarySearch(vocabulary, previous)];
        }

        return score;
    }

    private static float[][] NewCells(TransformerModel model, int rows)
    {
        var cells = new float[model.DecoderDepth][];
        for (var l = 0; l < cells.Length; l++)
            cells[l] = new float[rows * model.Dim];
        return cells;
    }

    private static void AddTopK(ReadOnlySpan<float> values, int k, int row, float baseScore, List<(int, int, float)> candidates)
    {
        Span<int> bestColumns = stackalloc int[k];
        Span<float> bestValues = stackalloc float[k];
        var count = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            if (count == k && v <= bestValues[k - 1])
                continue;
            var at = count < k ? count++ : k - 1;
            while (at > 0 && bestValues[at - 1] < v)
            {
                bestValues[at] = bestValues[at - 1];
                bestColumns[at] = bestColumns[at - 1];
                at--;
            }

            bestValues[at] = v;
            bestColumns[at] = i;
        }

        for (var i = 0; i < count; i++)
            candidates.Add((row, bestColumns[i], baseScore + bestValues[i]));
    }

    private sealed record Hypothesis(Hypothesis? Parent, int Token, float[]? Alignment, sbyte[]? State, float Score, int Length);
}

using System.Text;

namespace Wino.Mail.Translation.Text;

/// <summary>
/// Puts protected markers back into a translated sentence. Each marker becomes a cut between source tokens; the
/// cuts are moved to the target so that they keep their order and the target tokens on each side of every cut are,
/// in total, aligned as much as possible to the source tokens on the same side (dynamic programming over the soft
/// alignment the decoder gives). Cuts only fall between words, never inside one.
/// </summary>
internal static class MarkerPlacement
{
    /// <summary>Cost of leaving a marked region empty in the target when its source has words.</summary>
    private const float EmptyRegionPenalty = 0.5f;

    /// <param name="sourceCuts">For each marker, in order, the number of source tokens before it.</param>
    /// <param name="alignment">For each target token, its weights over the source tokens (the last one is the end of sentence).</param>
    /// <param name="cutAllowed">For each target position 0..T, whether a cut may fall there.</param>
    /// <returns>For each marker, the number of target tokens before it.</returns>
    public static int[] MapCuts(IReadOnlyList<int> sourceCuts, float[][] alignment, bool[] cutAllowed)
    {
        var m = sourceCuts.Count;
        var t = alignment.Length;
        if (m == 0)
            return [];

        // mass[k, r]: weight of target token k on source region r (tokens between cut r - 1 and cut r).
        var mass = new float[t, m + 1];
        for (var k = 0; k < t; k++)
        {
            var row = alignment[k];
            for (var s = 0; s < row.Length; s++)
            {
                var region = 0;
                while (region < m && sourceCuts[region] <= s)
                    region++;
                mass[k, region] += row[s];
            }
        }

        var sourceWords = alignment.Length > 0 ? alignment[0].Length - 1 : 0;
        var hasWords = new bool[m + 1];
        for (var r = 0; r <= m; r++)
        {
            var from = r == 0 ? 0 : sourceCuts[r - 1];
            var to = r == m ? sourceWords : sourceCuts[r];
            hasWords[r] = to > from;
        }

        // score[r, k, e]: best total with the first k target tokens in regions 0..r, e = region r already has a token.
        var score = new float[m + 1, t + 1, 2];
        var back = new byte[m + 1, t + 1, 2];
        for (var r = 0; r <= m; r++)
        {
            for (var k = 0; k <= t; k++)
            {
                for (var e = 0; e < 2; e++)
                {
                    var best = float.NegativeInfinity;
                    byte from = 0;
                    if (e == 1 && k > 0)
                    {
                        // Target token k - 1 goes to region r.
                        for (byte p = 0; p < 2; p++)
                        {
                            var v = score[r, k - 1, p] + mass[k - 1, r];
                            if (v > best)
                                (best, from) = (v, p);
                        }
                    }
                    else if (e == 0 && r == 0 && k == 0)
                    {
                        best = 0f;
                    }
                    else if (e == 0 && r > 0 && cutAllowed[k])
                    {
                        // Region r starts at k.
                        for (byte p = 0; p < 2; p++)
                        {
                            var v = score[r - 1, k, p] - (p == 0 && hasWords[r - 1] ? EmptyRegionPenalty : 0f);
                            if (v >= best)
                                (best, from) = (v, p);
                        }
                    }

                    score[r, k, e] = best;
                    back[r, k, e] = from;
                }
            }
        }

        var cuts = new int[m];
        var state = score[m, t, 1] >= score[m, t, 0] - (hasWords[m] ? EmptyRegionPenalty : 0f) ? 1 : 0;
        for (int r = m, k = t; r > 0;)
        {
            var previous = back[r, k, state];
            if (state == 1)
            {
                k--;
            }
            else
            {
                cuts[r - 1] = k;
                r--;
            }

            state = previous;
        }

        return cuts;
    }

    /// <summary>
    /// Writes the target sentence with each marker at its cut: openings go before a word, closings after one, and
    /// literals and inline atoms keep the spacing they had in the source (a space on one side is restored around the
    /// openings or closings next to them).
    /// </summary>
    public static string Insert(string target, IReadOnlyList<(int Start, int End)> tokenSpans, IReadOnlyList<Marker> markers, int[] cuts)
    {
        var positions = new int[markers.Count];
        var previous = 0;
        for (var i = 0; i < markers.Count; i++)
        {
            var k = cuts[i];
            int position;
            var attachBefore = markers[i].Kind == MarkerKind.Close || (IsSpaced(markers[i].Kind) && !markers[i].SpaceBefore);
            if (attachBefore)
                position = k == 0 ? 0 : tokenSpans[k - 1].End;
            else
                position = k >= tokenSpans.Count ? target.Length : tokenSpans[k].Start;
            position = Math.Max(position, previous);
            positions[i] = previous = position;
        }

        var builder = new StringBuilder(target.Length + markers.Count * 8);
        var last = 0;
        var openRun = -1;
        var spaceAfter = false;
        for (var i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            if (positions[i] > last)
            {
                AppendText(builder, target, last, positions[i], ref spaceAfter);
                last = positions[i];
                openRun = -1;
            }

            if (marker.Kind != MarkerKind.Close && spaceAfter)
            {
                builder.Append(' ');
                spaceAfter = false;
            }

            if (IsSpaced(marker.Kind) && marker.SpaceBefore)
            {
                var at = openRun >= 0 ? openRun : builder.Length;
                if (at > 0 && !char.IsWhiteSpace(builder[at - 1]))
                    builder.Insert(at, ' ');
            }

            if (marker.Kind == MarkerKind.Open)
                openRun = openRun >= 0 ? openRun : builder.Length;
            else
                openRun = -1;
            builder.Append(marker.Value);
            if (IsSpaced(marker.Kind))
                spaceAfter = marker.SpaceAfter;
        }

        AppendText(builder, target, last, target.Length, ref spaceAfter);
        return builder.ToString();
    }

    private static bool IsSpaced(MarkerKind kind) => kind is MarkerKind.Literal or MarkerKind.Atom;

    private static void AppendText(StringBuilder builder, string target, int from, int to, ref bool spaceAfter)
    {
        if (to <= from)
            return;
        if (spaceAfter && !char.IsWhiteSpace(target[from]))
            builder.Append(' ');
        spaceAfter = false;
        builder.Append(target, from, to - from);
    }

    /// <summary>
    /// Where a cut may fall between target tokens (0..T): at white space, or where one side of the touching text is
    /// only punctuation. Never inside a word, a number, an address or the bytes of one character.
    /// </summary>
    public static bool[] WordBoundaries(string text, IReadOnlyList<(int Start, int End)> spans)
    {
        var allowed = new bool[spans.Count + 1];
        allowed[0] = allowed[spans.Count] = true;
        for (var k = 1; k < spans.Count; k++)
        {
            var (previousStart, end, start) = (spans[k - 1].Start, spans[k - 1].End, spans[k].Start);
            if (start == previousStart && end > start)
                continue; // byte pieces of one character share its span
            if (start != end || start == 0 || start == text.Length || char.IsWhiteSpace(text[start - 1]) || char.IsWhiteSpace(text[start]))
            {
                allowed[k] = start >= end;
                continue;
            }

            var wordStart = start;
            while (wordStart > 0 && !char.IsWhiteSpace(text[wordStart - 1]))
                wordStart--;
            var wordEnd = start;
            while (wordEnd < text.Length && !char.IsWhiteSpace(text[wordEnd]))
                wordEnd++;
            allowed[k] = !HasLetterOrDigit(text.AsSpan(wordStart, start - wordStart)) || !HasLetterOrDigit(text.AsSpan(start, wordEnd - start));
        }

        return allowed;
    }

    private static bool HasLetterOrDigit(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (char.IsLetterOrDigit(c))
                return true;
        return false;
    }
}

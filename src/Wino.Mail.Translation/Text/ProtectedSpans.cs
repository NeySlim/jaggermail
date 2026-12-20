using System.Text.RegularExpressions;

namespace Wino.Mail.Translation.Text;

/// <summary>
/// Parts of a sentence that must come back exactly as written: links, e-mail addresses, bare domain names and runs of
/// one repeated character ("!!!!", "-----"). The model still reads them, so the sentence around them translates
/// naturally; the word it writes for each is then replaced by the original.
/// </summary>
internal static partial class ProtectedSpans
{
    /// <summary>A target word must share this share of letter pairs with the original to be taken as its copy.</summary>
    private const float MinimumSimilarity = 0.5f;

    public static List<(int Start, int End)> Find(string sentence)
    {
        var spans = new List<(int, int)>();
        foreach (Match match in Pattern().Matches(sentence))
        {
            var end = match.Index + match.Length;
            if (match.Groups["link"].Success)
            {
                // Trailing punctuation belongs to the sentence, a closing bracket only when the link opened none.
                while (end > match.Index && (sentence[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '"' or '’'
                    || (sentence[end - 1] == ')' && sentence.AsSpan(match.Index, end - match.Index).IndexOf('(') < 0)))
                    end--;
            }

            if (end > match.Index)
                spans.Add((match.Index, end));
        }

        return spans;
    }

    /// <summary>
    /// Replaces, in a translation, the model's copy of each original (the most similar unused word) by the original.
    /// The tokens of a replaced word all get its new range, so no marker is put inside it. Returns the originals for
    /// which no copy was found, by index.
    /// </summary>
    public static List<int> Restore(ref string text, List<(int Start, int End)> tokenSpans, IReadOnlyList<string> originals)
    {
        var missing = new List<int>();
        var words = Words(text);
        var used = new bool[words.Count];
        for (var o = 0; o < originals.Count; o++)
        {
            var original = originals[o];
            var best = -1;
            var bestScore = MinimumSimilarity;
            for (var w = 0; w < words.Count; w++)
            {
                if (used[w])
                    continue;
                var (start, end) = Trim(text, words[w], original);
                var score = Similarity(text.AsSpan(start, end - start), original);
                if (score > bestScore)
                    (best, bestScore) = (w, score);
            }

            if (best < 0)
            {
                missing.Add(o);
                continue;
            }

            used[best] = true;
            var (from, to) = Trim(text, words[best], original);
            text = string.Concat(text.AsSpan(0, from), original, text.AsSpan(to));
            var delta = original.Length - (to - from);
            for (var k = 0; k < tokenSpans.Count; k++)
            {
                var (s, e) = tokenSpans[k];
                if (e > from && s < to)
                    tokenSpans[k] = (from, from + original.Length);
                else if (s >= to)
                    tokenSpans[k] = (s + delta, e + delta);
            }

            for (var w = 0; w < words.Count; w++)
                if (words[w].Start >= to)
                    words[w] = (words[w].Start + delta, words[w].End + delta);
            words[best] = (from, from + original.Length);
        }

        return missing;
    }

    private static List<(int Start, int End)> Words(string text)
    {
        var words = new List<(int, int)>();
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
                i++;
            words.Add((start, i));
        }

        return words;
    }

    // A word without what surrounds the copy: punctuation the original does not have at that end, and letters or
    // digits when the original ends with punctuation ("you!!!!" holds the copy of "!!!!").
    private static (int Start, int End) Trim(string text, (int Start, int End) word, string original)
    {
        var (start, end) = word;
        while (start < end && Outside(text[start], original[0]))
            start++;
        while (end > start && Outside(text[end - 1], original[^1]))
            end--;
        return (start, end);
    }

    private static bool Outside(char c, char edge) => c != edge && (!char.IsLetterOrDigit(c) || !char.IsLetterOrDigit(edge));

    // Dice coefficient over the pairs of adjacent characters, ignoring case.
    private static float Similarity(ReadOnlySpan<char> word, string original)
    {
        if (word.Length < 2 || original.Length < 2)
            return word.Equals(original, StringComparison.OrdinalIgnoreCase) ? 1f : 0f;
        var pairs = new Dictionary<(char, char), int>();
        for (var i = 0; i + 1 < original.Length; i++)
        {
            var key = (char.ToLowerInvariant(original[i]), char.ToLowerInvariant(original[i + 1]));
            pairs[key] = pairs.GetValueOrDefault(key) + 1;
        }

        var shared = 0;
        for (var i = 0; i + 1 < word.Length; i++)
        {
            var key = (char.ToLowerInvariant(word[i]), char.ToLowerInvariant(word[i + 1]));
            if (pairs.TryGetValue(key, out var count) && count > 0)
            {
                pairs[key] = count - 1;
                shared++;
            }
        }

        return 2f * shared / (word.Length - 1 + original.Length - 1);
    }

    [GeneratedRegex("""
        (?<link>(?:[a-z][a-z0-9+.-]*://|www\.)[^\s<>"«»]+)
        |[\p{L}\p{N}._%+-]+@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+
        |(?<![\p{L}\p{N}@.\-])[a-z0-9][a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,6}(?![\p{L}\p{N}@])(?!\.[a-z0-9])
        |(?<!\S)(\S)\1{3,}(?!\S)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

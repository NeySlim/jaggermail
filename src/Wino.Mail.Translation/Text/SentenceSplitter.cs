namespace Wino.Mail.Translation.Text;

/// <summary>
/// Splits text into sentences: at line breaks (leaving out the "> " marks of quoted lines), at the given break positions, and after . ! ? … (and closing quotes
/// or brackets) followed by space and a capital, a digit or an opening quote, unless the word before the period is
/// a known abbreviation, a single letter or a number.
/// </summary>
internal static class SentenceSplitter
{
    // Titles and abbreviations that never end a sentence (English, French, German, Spanish, Italian, Dutch).
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr", "mrs", "ms", "dr", "prof", "st", "jr", "inc", "ltd", "corp", "dept", "e.g", "i.e", "etc", "vs", "cf",
        "mme", "mmes", "mlle", "mlles", "pr", "ste", "av", "bd", "c.-à-d", "p.ex", "hr", "fr", "frl", "z.b", "u.a", "bzw",
        "usw", "evtl", "ggf", "inkl", "zzgl", "bspw", "d.h", "sr", "sra", "srta", "ud", "uds", "dott", "sig", "avv", "ing",
        "dhr", "mevr", "bijv",
    };

    // Abbreviations that end a sentence unless a number follows ("n° 12", "p. 4", "env. 3 km", "Tel. 02").
    private static readonly HashSet<string> BeforeNumber = new(StringComparer.OrdinalIgnoreCase)
    {
        "no", "nr", "nº", "n°", "num", "núm", "p", "pp", "pag", "pág", "art", "vol", "ch", "chap", "fig", "tel", "tél", "fax",
        "ca", "env", "approx", "min", "max", "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov",
        "dec", "janv", "févr", "avr", "juil", "déc", "réf", "ref", "abs", "geb",
    };

    /// <summary>Returns [start, end) ranges of sentences, trimmed of surrounding white space.</summary>
    public static List<(int Start, int End)> Split(string text, IReadOnlyCollection<int> forcedBreaks, string language)
    {
        var result = new List<(int, int)>();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == '\n' || text[i] == '\r' || (forcedBreaks.Contains(i) && i > start))
            {
                SplitLine(text, SkipQuotePrefix(text, start, i), i, language == "de", result);
                start = i;
            }
        }

        return result;
    }

    // The "> " marks of a quoted line are not part of its sentences, so they stay as they are.
    private static int SkipQuotePrefix(string text, int start, int end)
    {
        var i = start;
        while (i < end && text[i] is ' ' or '\t' or '\n' or '\r')
            i++;
        if (i == end || text[i] != '>')
            return start;
        while (i < end && text[i] is '>' or ' ' or '\t')
            i++;
        return i;
    }

    private static void SplitLine(string text, int start, int end, bool ordinalNumbers, List<(int, int)> result)
    {
        var sentenceStart = start;
        for (var i = start; i < end; i++)
        {
            if (text[i] is not ('.' or '!' or '?' or '…' or '。' or '！' or '？'))
                continue;
            var j = i + 1;
            while (j < end && text[j] is '.' or '!' or '?' or '…')
                j++;
            while (j < end && text[j] is '"' or '\'' or '»' or '”' or '’' or ')' or ']')
                j++;
            var k = j;
            while (k < end && text[k] is ' ' or '\t' or '\u00A0' or '\u202F')
                k++;
            if (k == end || k == j && text[i] is not ('。' or '！' or '？'))
                continue;
            var next = text[k];
            var startsSentence = char.IsUpper(next) || char.IsDigit(next) || next is '"' or '«' or '“' or '(' or '¿' or '¡' or '[' or '-' or '•';
            if (!startsSentence || (text[i] == '.' && j == i + 1 && IsAbbreviation(text, start, i, char.IsDigit(next), ordinalNumbers)))
                continue;
            Add(text, sentenceStart, j, result);
            sentenceStart = k;
            i = k - 1;
        }

        Add(text, sentenceStart, end, result);
    }

    private static bool IsAbbreviation(string text, int lineStart, int period, bool numberFollows, bool ordinalNumbers)
    {
        var w = period;
        while (w > lineStart && !char.IsWhiteSpace(text[w - 1]) && text[w - 1] is not ('(' or '"' or '«'))
            w--;
        var word = text.AsSpan(w, period - w);
        if (word.IsEmpty)
            return false;
        if (word.Length == 1 && char.IsUpper(word[0]))
            return true;
        var allDigits = true;
        foreach (var c in word)
            allDigits &= char.IsDigit(c);
        return (ordinalNumbers && allDigits && word.Length <= 2)
            || Abbreviations.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word)
            || (numberFollows && BeforeNumber.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word));
    }

    private static void Add(string text, int start, int end, List<(int, int)> result)
    {
        while (start < end && char.IsWhiteSpace(text[start]))
            start++;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
            end--;
        if (end > start)
            result.Add((start, end));
    }
}

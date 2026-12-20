#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Services.LocalAi.KeySentences;

/// <summary>
/// The one to three sentences of a mail worth reading first, copied word for word: what is asked, the decision or the
/// news, the date, amount or place that matters. Nothing when the mail is already short or when nothing stands out.
/// </summary>
internal static partial class KeySentenceExtractor
{
    /// <param name="body">The plain text of the mail. Markup gives no summary; only the first <see cref="Rules.MaxInputChars"/> characters are read.</param>
    /// <param name="spans">Facts already found in the mail, such as <see cref="WinoAiSpans.From"/> of its stored insights.</param>
    public static IReadOnlyList<KeySentence> Extract(string body, IReadOnlyList<KeySpan>? spans = null)
    {
        if (string.IsNullOrWhiteSpace(body) || IsMarkup(body))
            return [];

        var sentences = SentenceSegmenter.Split(body, MailCleaner.Clean(Head(body)));
        var content = SentenceScorer.Score(sentences, spans ?? []).Where(static s => !s.IsExcluded).ToList();
        if (IsShort(content))
            return [];

        return Choose(content).Select(static s => new KeySentence(s.Sentence.Start, s.Sentence.End, s.Sentence.Text)).ToList();
    }

    /// <summary>Whether the start of <paramref name="body"/> is HTML rather than plain text: such a body gives no key sentence.</summary>
    public static bool IsMarkup(string body) => Markup().IsMatch(body.AsSpan(0, Math.Min(body.Length, Rules.MaxInputChars)));

    /// <summary>The body up to <see cref="Rules.MaxInputChars"/>, cut at a line break so that offsets stay those of the body.</summary>
    private static string Head(string body)
    {
        if (body.Length <= Rules.MaxInputChars)
            return body;

        var cut = body.LastIndexOf('\n', Rules.MaxInputChars - 1);
        return body[..(cut > 0 ? cut : Rules.MaxInputChars)];
    }

    /// <summary>Two sentences or fewer, or no more than two that say something and that fit in a summary anyway.</summary>
    private static bool IsShort(List<ScoredSentence> content)
    {
        if (content.Count <= Rules.ShortMailSentences)
            return true;

        var substantive = content.Where(static s => !s.IsCourtesy && MailCleaner.WordCount(s.Sentence.Text) >= 3).ToList();
        return substantive.Count <= Rules.ShortMailSentences && content.Sum(static s => s.Sentence.Text.Length + 1) <= Rules.ShortMailChars;
    }

    private static List<ScoredSentence> Choose(List<ScoredSentence> content)
    {
        var best = content.Max(static s => s.Score);
        var threshold = Math.Max(Rules.MinScore, best * Rules.MinShare);
        var chosen = new SortedSet<int>();
        var candidates = Enumerable.Range(0, content.Count).Where(i => content[i].Score >= threshold).OrderByDescending(i => content[i].Score);

        foreach (var index in candidates)
        {
            if (chosen.Contains(index))
                continue;

            // "Sinon, …" needs the sentence before it, and completes it when it comes right after.
            var unit = new List<int>(3);
            if (content[index].IsDependent && index > 0 && !chosen.Contains(index - 1))
                unit.Add(index - 1);
            unit.Add(index);
            var next = index + 1;
            if (next < content.Count && content[next] is { IsDependent: true, Score: >= 0 } && !chosen.Contains(next) && TryAdd(content, chosen, [.. unit, next]))
                continue;

            TryAdd(content, chosen, unit);
        }

        return chosen.Select(i => content[i]).ToList();
    }

    private static bool TryAdd(List<ScoredSentence> content, SortedSet<int> chosen, List<int> unit)
    {
        var length = chosen.Concat(unit).Sum(i => content[i].Sentence.Text.Length + 1) - 1;
        if (chosen.Count + unit.Count > Rules.MaxSentences || length > Rules.MaxChars)
            return false;
        if (unit.Any(u => chosen.Any(c => Similarity(content[c].Words, content[u].Words) >= Rules.NearDuplicate)))
            return false;

        chosen.UnionWith(unit);
        return true;
    }

    private static double Similarity(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
            return 0;

        var shared = a.Count(b.Contains);
        return (double)shared / (a.Count + b.Count - shared);
    }

    [GeneratedRegex(@"<(html|body|div|p|br|table|span|td)[\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex Markup();
}

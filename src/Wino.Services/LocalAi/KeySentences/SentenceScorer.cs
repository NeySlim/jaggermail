#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Wino.Services.LocalAi.KeySentences;

/// <summary>What a sentence carries, found by the patterns or by the stored insights.</summary>
[Flags]
internal enum Facts
{
    None = 0,
    Date = 1,
    Time = 2,
    Amount = 4,
    Place = 8,
    Code = 16,
    Timing = Date | Time,
    Hard = Timing | Amount | Code,
}

/// <summary>A scored sentence. An excluded one is never shown: a footer, or text written for an AI rather than for the reader.</summary>
internal sealed record ScoredSentence(Sentence Sentence, double Score, Facts Facts, bool IsExcluded, bool IsCourtesy, bool IsDependent, HashSet<string> Words);

internal static partial class SentenceScorer
{
    public static List<ScoredSentence> Score(List<Sentence> sentences, IReadOnlyList<KeySpan> spans)
    {
        var addressedToAi = sentences.Where(static s => Rules.AddressedToAi.IsMatch(s.Text)).Select(static s => s.Paragraph).ToHashSet();
        var scored = new List<ScoredSentence>(sentences.Count);
        var lead = true;
        foreach (var sentence in sentences)
        {
            var text = sentence.Text;
            var facts = FindFacts(text) | FactsFromSpans(text, spans);
            var isExcluded = Rules.Boilerplate.IsMatch(text) || addressedToAi.Contains(sentence.Paragraph);
            var isCourtesy = Rules.CourtesyCue.IsMatch(text);
            var words = MailCleaner.WordCount(text);
            var request = Rules.OptionalCondition.Replace(text, " ");

            var score = 0.0;
            if (Rules.AskCue.IsMatch(request) || Rules.Requirement.IsMatch(request) || Rules.ImperativeStart.IsMatch(text) || Rules.AskQuestion.IsMatch(text))
                score += Rules.Ask;
            else if (Rules.SoftAskCue.IsMatch(text))
                score += Rules.SoftAsk;
            if (text.TrimEnd().EndsWith('?'))
                score += Rules.Question;
            if (Rules.NewsCue.IsMatch(text))
                score += Rules.News;
            if (Rules.ReversalCue.IsMatch(text))
                score += Rules.Reversal;
            if ((facts & Facts.Timing) != 0)
                score += Rules.DateOrTime + (Rules.DeadlineCue.IsMatch(text) ? Rules.Deadline : 0);
            if ((facts & Facts.Timing) == Facts.Timing)
                score += Rules.Appointment;
            if (facts.HasFlag(Facts.Amount))
                score += Rules.Amount;
            if (facts.HasFlag(Facts.Place))
                score += Rules.Place;
            if (facts.HasFlag(Facts.Code))
                score += Rules.Code;
            if (Rules.LabelLine.IsMatch(text) && (facts & Facts.Hard) != 0)
                score += Rules.FactLine;
            if (isCourtesy)
                score += Rules.Courtesy;
            if (Rules.FillerCue.IsMatch(text))
                score += Rules.Filler;
            if (words < 4 && (facts & Facts.Hard) == 0)
                score += Rules.Fragment;
            if (text.Length > Rules.LongSentence)
                score += Rules.Long;
            if (lead && !isExcluded && !isCourtesy)
            {
                score += Rules.Lead;
                lead = false;
            }

            scored.Add(new ScoredSentence(sentence, score, facts, isExcluded, isCourtesy, Rules.DependentStart.IsMatch(text), ContentWords(text)));
        }

        return scored;
    }

    private static Facts FindFacts(string text)
    {
        var facts = Facts.None;
        if (Rules.DayWord.IsMatch(text) || NumericDate().IsMatch(text) || DayOfMonth().IsMatch(text) || Delay().IsMatch(text) || HasDatedMonth(text))
            facts |= Facts.Date;
        if (Time().IsMatch(text))
            facts |= Facts.Time;
        if (Amount().IsMatch(text))
            facts |= Facts.Amount;
        if (Rules.PlaceWord.IsMatch(text))
            facts |= Facts.Place;
        if (Code().IsMatch(text))
            facts |= Facts.Code;
        return facts;
    }

    /// <summary>A month name counts only next to a number: "mars", "may" and "sept" are also ordinary words.</summary>
    private static bool HasDatedMonth(string text)
    {
        foreach (Match month in Rules.Month.Matches(text))
        {
            var before = text[Math.Max(0, month.Index - 8)..month.Index];
            var after = text[(month.Index + month.Length)..Math.Min(text.Length, month.Index + month.Length + 6)];
            if (before.Any(char.IsDigit) || after.Any(char.IsDigit))
                return true;
        }

        return false;
    }

    private static Facts FactsFromSpans(string text, IReadOnlyList<KeySpan> spans)
    {
        var facts = Facts.None;
        foreach (var span in spans)
        {
            if (!Contains(text, span.Text))
                continue;

            facts |= span.Kind switch
            {
                KeySpanKind.Date => Facts.Date,
                KeySpanKind.Time => Facts.Time,
                KeySpanKind.Amount => Facts.Amount,
                KeySpanKind.Place => Facts.Place,
                _ => Facts.Code,
            };
        }

        return facts;
    }

    private static bool Contains(string sentence, string span)
    {
        var folded = Spaces().Replace(span.Trim(), " ");
        return folded.Length > 1 && sentence.Contains(folded, StringComparison.OrdinalIgnoreCase);
    }

    public static HashSet<string> ContentWords(string text)
        => Word().Matches(text).Select(match => match.Value.ToLowerInvariant()).Where(word => word.Length > 2).ToHashSet();

    [GeneratedRegex(@"(?<!\p{L})(sous|dans|d'ici|en|within|in|innerhalb|binnen|entro|tra|en|dentro de|через|в течение)\s(\d+|deux|trois|quatre|cinq|huit|dix|quinze|two|three|five|ten)\s(jours?|semaines?|mois|heures?|minutes?|days?|weeks?|months?|hours?|tage?n?|wochen?|stunden?|giorni|settimane|ore|días|semanas|horas|gün|hafta|saat|дн\p{L}*|недел\p{L}*|час\p{L}*)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex Delay();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(\d{1,2}\s?h\s?(\d{2})?|\d{1,2}[:.]\d{2}(?![\d.,])|\d{1,2}(\s?[:.]\d{2})?\s?(a\.m\.|p\.m\.|am|pm|uhr)|ore\s\d{1,2})(?![\p{L}\p{N}])", RegexOptions.IgnoreCase)]
    private static partial Regex Time();

    [GeneratedRegex(@"(?<![\d.,])\d{1,2}[/.]\d{1,2}[/.]\d{2,4}(?![\d.,])")]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"(?<!\p{L})(le|du|au|the)\s\d{1,2}(er|st|nd|rd|th)?(?!\p{L}|\d|\s?%|\s?€)|(?<![\p{L}\p{N}])\d{1,2}(st|nd|rd|th)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex DayOfMonth();

    [GeneratedRegex(@"\p{Sc}\s?\d|\d[\d\s.,]*(k\b)?\s?(\p{Sc}|euros?|eur|usd|chf|gbp|brl|reais|dollars?|balles|tl|руб\p{L}*)(?!\p{L})|\d+([.,]\d+)?\s?%", RegexOptions.IgnoreCase)]
    private static partial Regex Amount();

    [GeneratedRegex(@"(n°|nº|n\.º|#|[Rr]éf\.?|[Rr]ef\.?)\s?[\p{L}\d][\p{L}\d/-]{2,}|(?<![\p{L}\p{N}-])(?=[\p{Lu}\d-]*\d)(?=[\p{Lu}\d-]*[\p{Lu}-])[\p{Lu}\d][\p{Lu}\d-]{5,}(?![\p{L}\p{N}])|(?<![\p{N}\s.,])\d{8,}(?![\p{N}])")]
    private static partial Regex Code();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}

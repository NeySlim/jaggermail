#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Wino.Services.Intelligence;

/// <summary>
/// The language of a mail's text from its most common short words, for the languages most mail is written in. Small
/// models name the wrong language often enough (a French mail called English, then "translated" by copying it) that
/// the model is asked only when these words do not decide.
/// </summary>
public static partial class MailTextLanguage
{
    private const int MinimumHits = 6;

    private static readonly FrozenDictionary<string, FrozenSet<string>> CommonWords = new Dictionary<string, FrozenSet<string>>
    {
        ["en"] = Words("the and of to is you that for with are this have your will please we our be it not"),
        ["fr"] = Words("le la les des est et vous nous pour dans une que pas sur avec du au aux ce cette qui merci"),
        ["de"] = Words("der die das und ist nicht sie wir mit für ein eine zu den ich bitte auf dem von"),
        ["es"] = Words("el los las que y es para con una por del no su usted gracias en al se"),
        ["it"] = Words("il che di per non una sono con gli del della grazie è le alla nel ci"),
        ["pt"] = Words("o os que não para com uma por você obrigado é do da em no na ao"),
        ["nl"] = Words("de het een en van is niet voor met wij u dat zijn op ook naar"),
        ["pl"] = Words("i w na się nie z do że jest to dla jak od po przez"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>A two-letter code, or null when the text is too short or no language clearly leads.</summary>
    public static string? Detect(string text)
    {
        var words = Word().Matches(text).Select(static match => match.Value.ToLowerInvariant()).ToList();
        var scores = CommonWords
            .Select(language => (Code: language.Key, Hits: words.Count(language.Value.Contains)))
            .OrderByDescending(static score => score.Hits)
            .ToList();

        var best = scores[0];
        var second = scores[1].Hits;
        return best.Hits >= MinimumHits && best.Hits * 2 >= second * 3 ? best.Code : null;
    }

    private static FrozenSet<string> Words(string words)
        => words.Split(' ').ToFrozenSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\p{L}+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}

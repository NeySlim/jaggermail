#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Wino.Services.LocalAi.KeySentences;

/// <summary>A line of the body, end exclusive and without its line break.</summary>
internal readonly record struct Line(int Start, int End);

/// <summary>
/// Keeps the part of a mail its sender wrote for this message: no quoted history, greeting, closing, signature or
/// trailing footer. Returns paragraphs of lines.
/// </summary>
internal static partial class MailCleaner
{
    public static List<List<Line>> Clean(string body) => Clean(body, SplitLines(body));

    private static List<List<Line>> Clean(string body, List<Line> lines)
    {
        var (own, forwarded) = SplitHistory(body, lines);
        DropGreeting(body, own);
        CutClosing(body, own);

        var paragraphs = new List<List<Line>>();
        List<Line>? current = null;
        foreach (var line in own)
        {
            if (IsBlank(body, line))
            {
                current = null;
                continue;
            }

            if (current is null)
                paragraphs.Add(current = []);
            current.Add(line);
        }

        DropTrailingFooter(body, paragraphs);
        if (forwarded is not null)
            paragraphs.AddRange(Clean(body, forwarded));
        return paragraphs;
    }

    private static List<Line> SplitLines(string body)
    {
        var lines = new List<Line>();
        var start = 0;
        for (var i = 0; i <= body.Length; i++)
        {
            if (i < body.Length && body[i] != '\n')
                continue;

            var end = i > start && body[i - 1] == '\r' ? i - 1 : i;
            lines.Add(new Line(start, end));
            start = i + 1;
        }

        return lines;
    }

    /// <summary>
    /// The lines written for this message, and a forwarded message to read with them. Replied-to history is dropped; a
    /// forwarded message is kept, since the sender asks the reader to look at it. Answers written between quoted lines are
    /// kept, the quoted lines become paragraph breaks. A body that is only a quote is read without its "&gt;" marks.
    /// </summary>
    private static (List<Line> Own, List<Line>? Forwarded) SplitHistory(string body, List<Line> lines)
    {
        var own = new List<Line>(lines.Count);
        var quoted = new List<Line>();
        for (var i = 0; i < lines.Count; i++)
        {
            var text = Text(body, lines[i]).Trim();
            if (IsQuoted(text) || (IsQuoted(i > 0 ? Text(body, lines[i - 1]).Trim() : string.Empty) && text.Length > 0 && char.IsLower(text[0])))
            {
                // A quoted line, or the wrapped end of one.
                quoted.Add(Unquote(body, lines[i]));
                own.Add(new Line(lines[i].Start, lines[i].Start));
                continue;
            }

            var nextText = i + 1 < lines.Count ? Text(body, lines[i + 1]).Trim() : string.Empty;
            var wrote = Wrote().IsMatch(text) ? 1 : Wrote().IsMatch(text + " " + nextText) ? 2 : 0;
            if (wrote > 0 && NextTextIsQuoted(body, lines, i + wrote))
            {
                // "Le 12 janv., Paul a écrit :" above "> …" lines: the quote follows, answers may come between its lines.
                i += wrote - 1;
                continue;
            }

            var isForward = ForwardSeparator().IsMatch(text);
            var isHistory = isForward
                || wrote > 0
                || QuoteSeparator().IsMatch(text)
                || (FromField().IsMatch(text) && lines.Skip(i + 1).Take(3).Any(line => HeaderField().IsMatch(Text(body, line))));
            if (!isHistory)
            {
                own.Add(lines[i]);
                continue;
            }

            var j = i + 1;
            while (j < lines.Count && (IsBlank(body, lines[j]) || HeaderField().IsMatch(Text(body, lines[j]))))
                j++;
            var below = lines.GetRange(j, lines.Count - j);
            if (!HasOwnText(body, own))
                return SplitHistory(body, below);
            return (own, isForward ? below : null);
        }

        return HasOwnText(body, own) || quoted.Count == 0 ? (own, null) : (quoted, null);
    }

    private static bool HasOwnText(string body, List<Line> lines)
        => lines.Any(line => !IsBlank(body, line) && !Rules.Greeting.IsMatch(Text(body, line).Trim()));

    private static bool IsQuoted(string text) => text.StartsWith('>');

    private static bool NextTextIsQuoted(string body, List<Line> lines, int from)
    {
        var next = lines.Skip(from).FirstOrDefault(line => !IsBlank(body, line));
        return next != default && IsQuoted(Text(body, next).Trim());
    }

    private static Line Unquote(string body, Line line)
    {
        var start = line.Start;
        while (start < line.End && (body[start] is '>' || char.IsWhiteSpace(body[start])))
            start++;
        return line with { Start = start };
    }

    private static void DropGreeting(string body, List<Line> lines)
    {
        var first = lines.FindIndex(line => !IsBlank(body, line));
        if (first < 0)
            return;

        var text = Text(body, lines[first]).Trim();
        var words = WordCount(text);
        var followedByBlank = first + 1 >= lines.Count || IsBlank(body, lines[first + 1]);
        if ((Rules.Greeting.IsMatch(text) && words <= 8) || (followedByBlank && words <= 4 && text[^1] is ',' or ':'))
        {
            lines.RemoveAt(first);
            return;
        }

        // "Bonjour Madame Petit, je me permets…": the greeting and the text share a line.
        var comma = text.IndexOf(',');
        if (Rules.Greeting.IsMatch(text) && comma is > 0 and < 40)
        {
            var offset = lines[first].Start + Text(body, lines[first]).IndexOf(text, StringComparison.Ordinal) + comma + 1;
            lines[first] = lines[first] with { Start = offset };
        }
    }

    /// <summary>
    /// Cuts the closing and what follows it, except a postscript. A closing formula is one only when a signature, a
    /// postscript or nothing follows it: a "Merci !" followed by more text only loses its own line.
    /// </summary>
    private static void CutClosing(string body, List<Line> lines)
    {
        var seenContent = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var text = Text(body, lines[i]).Trim();
            if (text.Length == 0)
                continue;

            var isSignatureMark = text is "--" or "__" || Rules.PoliteFormula.IsMatch(text);
            if (seenContent && (isSignatureMark || Rules.Closing.IsMatch(text)))
            {
                var next = lines.FindIndex(i + 1, line => !IsBlank(body, line));
                if (!isSignatureMark && next >= 0 && !IsPostScript(body, lines[next]) && !IsSignatureLine(Text(body, lines[next]).Trim()))
                {
                    lines[i] = new Line(lines[i].Start, lines[i].Start);
                    continue;
                }

                var tailEnd = i + 1;
                while (tailEnd < lines.Count && !IsPostScript(body, lines[tailEnd]))
                    tailEnd++;
                lines.RemoveRange(i, tailEnd - i);
                if (i == lines.Count)
                    return;
                lines.Insert(i, new Line(lines[i].Start, lines[i].Start));
                continue;
            }

            seenContent = true;
        }
    }

    private static bool IsPostScript(string body, Line line) => Rules.PostScript.IsMatch(Text(body, line).TrimStart());

    /// <summary>Drops trailing paragraphs that are a signature (short lines without sentences) or a legal or unsubscribe footer.</summary>
    private static void DropTrailingFooter(string body, List<List<Line>> paragraphs)
    {
        while (paragraphs.Count > 1)
        {
            var last = paragraphs[^1];
            var isSignature = last.All(line => IsSignatureLine(Text(body, line).Trim()));
            var isFooter = last.Any(line => Rules.Boilerplate.IsMatch(Text(body, line)));
            if (!isSignature && !isFooter)
                return;

            paragraphs.RemoveAt(paragraphs.Count - 1);
        }
    }

    private static bool IsSignatureLine(string text)
        => WordCount(text) <= 8 && text.Length > 0 && text[^1] is not ('.' or '!' or '?' or ':') && !text.Contains(". ", StringComparison.Ordinal);

    public static string Text(string body, Line line) => body[line.Start..line.End];

    public static bool IsBlank(string body, Line line) => body.AsSpan(line.Start, line.End - line.Start).IsWhiteSpace();

    public static int WordCount(string text) => WordPattern().Count(text);

    [GeneratedRegex(@"\p{L}[\p{L}\p{N}'’-]*|\p{N}+")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"^(-{2,}|_{2,}).{0,12}(original message|message d'origine|ursprüngliche nachricht|mensaje original|messaggio originale|исходное сообщение)|^_{10,}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuoteSeparator();

    [GeneratedRegex(@"^(-{2,}|_{2,}).{0,12}(message transféré|forwarded message|weitergeleitete nachricht|mensaje reenviado|messaggio inoltrato|пересылаемое сообщение)|^(début du message réexpédié|begin forwarded message)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForwardSeparator();

    [GeneratedRegex(@"^(le|on|am|el|il|em|в)\s.{6,}(a écrit|wrote|schrieb|escribió|ha scritto|escreveu|yazdı|написал\p{L}*)\s*:?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Wrote();

    [GeneratedRegex(@"^\s*\*?(de|from|von|da)\s?\*?\s?:\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FromField();

    [GeneratedRegex(@"^\s*\*?(de|from|von|da|envoyé|sent|gesendet|inviato|enviado|date|datum|à|to|an|objet|subject|betreff|oggetto|asunto|cc)\s?\*?\s?:\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderField();
}

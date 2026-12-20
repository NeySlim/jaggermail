#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Wino.Services.LocalAi.KeySentences;

internal sealed record Sentence(int Start, int End, string Text, int Paragraph);

/// <summary>
/// Cuts paragraphs into sentences. Lines broken by the mail client are joined back; list items, "Label: value" lines and
/// lines of text written without punctuation stand alone. A period after an abbreviation, an initial or a day number
/// before a month does not end a sentence.
/// </summary>
internal static partial class SentenceSegmenter
{
    public static List<Sentence> Split(string body, List<List<Line>> paragraphs)
    {
        var sentences = new List<Sentence>();
        for (var p = 0; p < paragraphs.Count; p++)
        {
            foreach (var chunk in Chunks(body, paragraphs[p]))
                SplitChunk(body, chunk, p, sentences);
        }

        return sentences;
    }

    /// <summary>Groups the lines of a paragraph into runs of text that only punctuation can split further.</summary>
    private static List<List<Line>> Chunks(string body, List<Line> paragraph)
    {
        var lines = paragraph.Select(line => Trim(body, line)).ToList();
        var unpunctuated = lines.All(line => !EndsSentence(body, line)) && !lines.Any(line => InnerStop().IsMatch(MailCleaner.Text(body, line)));
        var chunks = new List<List<Line>>();
        for (var i = 0; i < lines.Count; i++)
        {
            var joins = i > 0 && !unpunctuated && Continues(body, lines[i - 1], lines[i]);
            if (joins)
                chunks[^1].Add(lines[i]);
            else
                chunks.Add([lines[i]]);
        }

        return chunks;
    }

    private static bool Continues(string body, Line previous, Line line)
    {
        var before = MailCleaner.Text(body, previous);
        var text = MailCleaner.Text(body, line);
        if (EndsSentence(body, previous) || ListItem().IsMatch(text) || Rules.LabelLine.IsMatch(before) || Rules.LabelLine.IsMatch(text))
            return false;

        return char.IsLower(text[0]) || before.EndsWith(',') || ShortLastWord().IsMatch(before) || before.Length >= 60;
    }

    private static bool EndsSentence(string body, Line line)
    {
        var text = MailCleaner.Text(body, line).TrimEnd('»', '"', '”', ')', ' ');
        return text.Length > 0 && text[^1] is '.' or '!' or '?' or '…' or ':' or ';';
    }

    private static void SplitChunk(string body, List<Line> chunk, int paragraph, List<Sentence> sentences)
    {
        // The chunk as one string with single spaces between lines, and where each character comes from in the body.
        var text = new StringBuilder();
        var origin = new List<int>();
        foreach (var line in chunk)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
                origin.Add(line.Start);
            }

            for (var i = line.Start; i < line.End; i++)
            {
                var c = body[i];
                if (char.IsWhiteSpace(c) && text.Length > 0 && text[^1] == ' ')
                    continue;
                text.Append(char.IsWhiteSpace(c) ? ' ' : c);
                origin.Add(i);
            }
        }

        var s = text.ToString();
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is not ('.' or '!' or '?' or '…'))
                continue;

            var end = i + 1;
            while (end < s.Length && s[end] is '.' or '!' or '?' or '»' or '"' or '”' or ')' or '…')
                end++;
            if (end < s.Length && s[end] != ' ')
                continue;

            var next = end + 1 < s.Length ? s.AsSpan(end + 1) : [];
            if (next.Length > 0 && !IsBreak(s, i, next))
                continue;

            Add(s, origin, start, end, paragraph, sentences);
            start = end + 1;
            i = end;
        }

        Add(s, origin, start, s.Length, paragraph, sentences);
    }

    private static bool IsBreak(string text, int stop, ReadOnlySpan<char> next)
    {
        var first = next[0];
        var startsUpper = char.IsUpper(first) || first is '«' or '"' or '“' or '(' or '-' or '–' or '•' || char.IsDigit(first);
        if (text[stop] != '.')
            return !char.IsLower(first);
        if (!startsUpper)
            return false;

        var wordStart = stop;
        while (wordStart > 0 && (char.IsLetterOrDigit(text[wordStart - 1]) || text[wordStart - 1] == '.'))
            wordStart--;
        var word = text[wordStart..stop];
        var length = 0;
        while (length < next.Length && char.IsLetterOrDigit(next[length]))
            length++;
        var nextWord = next[..length].ToString();

        if (Rules.SentenceFinalAbbreviations.Contains(word))
            return nextWord.Length > 1 && char.IsUpper(nextWord[0]) && nextWord.Skip(1).Any(char.IsLower);
        if (Rules.Abbreviations.Contains(word) || (word.Length == 1 && char.IsUpper(word[0]) && !IsLabel(text, wordStart)))
            return false;
        if (word.Length is 1 or 2 && word.All(char.IsDigit) && Rules.Month.Match(nextWord) is { Success: true } month && month.Length == nextWord.Length)
            return false;

        return true;
    }

    /// <summary>"bât. B.", "salle A.": a capital letter after an abbreviation or a place is a label that can end a sentence, not an initial.</summary>
    private static bool IsLabel(string text, int letter)
    {
        var before = text.AsSpan(0, letter).TrimEnd();
        var previous = before[(before.LastIndexOf(' ') + 1)..];
        return previous.EndsWith('.') || Rules.PlaceWord.IsMatch(previous);
    }

    private static void Add(string text, List<int> origin, int start, int end, int paragraph, List<Sentence> sentences)
    {
        while (start < end && text[start] == ' ')
            start++;
        while (end > start && text[end - 1] == ' ')
            end--;
        if (end > start && text.AsSpan(start, end - start).ContainsAnyExcept(Punctuation))
            sentences.Add(new Sentence(origin[start], origin[end - 1] + 1, text[start..end], paragraph));
    }

    private static Line Trim(string body, Line line)
    {
        var (start, end) = (line.Start, line.End);
        while (start < end && char.IsWhiteSpace(body[start]))
            start++;
        while (end > start && char.IsWhiteSpace(body[end - 1]))
            end--;
        return new Line(start, end);
    }

    private static readonly SearchValues<char> Punctuation = SearchValues.Create(" .,;:!?…-–—•*_=|>");

    [GeneratedRegex(@"^\s*([-*•–·]|\d{1,2}[.)]|[a-z]\))\s")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"(^|\s)(\p{Ll}{1,3}|[,'’])$")]
    private static partial Regex ShortLastWord();

    [GeneratedRegex(@"[.!?…]\s+\S")]
    private static partial Regex InnerStop();
}

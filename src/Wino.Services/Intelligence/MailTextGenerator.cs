#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Ai;
using Wino.Mail.Contracts.Content;
using Wino.Services.Extensions;
using Wino.Tuval.Extraction;

namespace Wino.Services.Intelligence;

/// <summary>Summary and rewrite with the provider selected for the writing tools, translation with the provider chosen for translation. No fallback to another provider or to the on-device engine.</summary>
public sealed partial class MailTextGenerator(AiProviderService providers) : IMailTextGenerator
{
    private const string UndeterminedLanguage = "und";
    private const int LanguageSampleCharacters = 1_500;
    private const int MinimumSummaryCharacters = 1_000;
    private const int MaximumSummaryHalvings = 3;
    private const int MaximumConsecutiveRetryFailures = 3;

    public async Task<string> SummarizeAsync(IReadOnlyList<MailContentSegment> segments, string languageCode, CancellationToken cancellationToken = default)
    {
        using var client = await providers.CreateWritingToolsClientAsync(cancellationToken).ConfigureAwait(false);
        var budget = client.Budget.SummaryCharacters;

        // The budget is a guess: a server with a smaller context says so, and the text is split again in halves.
        for (var halvings = 0; ; halvings++)
        {
            try
            {
                return await SummarizeAsync(client, segments, languageCode, budget, cancellationToken).ConfigureAwait(false);
            }
            catch (AiProviderException exception) when (exception is { Error: AiProviderError.TooLong, Detail: AiProviderErrorDetail.None } &&
                                                         halvings < MaximumSummaryHalvings && budget / 2 >= MinimumSummaryCharacters)
            {
                budget /= 2;
            }
        }
    }

    private static async Task<string> SummarizeAsync(AiTextClient client, IReadOnlyList<MailContentSegment> segments, string languageCode, int budget, CancellationToken cancellationToken)
    {
        var chunks = SplitText(segments.Select(static segment => segment.Text), budget);
        var maxTokens = Math.Min(client.Budget.MaxOutputTokens, 4_096);

        if (chunks.Count <= 1)
        {
            return CleanSummary(await client.CompleteAsync("summary", MailTextPrompts.SummarySystem(languageCode),
                MailTextPrompts.Block(MailTextPrompts.EmailTag, chunks.FirstOrDefault() ?? string.Empty), AiTextEffort.Low, maxTokens, cancellationToken).ConfigureAwait(false));
        }

        // Too long for one request: notes per part, then notes of notes until they fit, then one summary.
        while (chunks.Count > 1)
        {
            var notes = new List<string>(chunks.Count);
            for (var i = 0; i < chunks.Count; i++)
            {
                var note = await client.CompleteAsync("summary-part", MailTextPrompts.PartialSummarySystem(languageCode, i + 1, chunks.Count),
                    MailTextPrompts.Block(MailTextPrompts.EmailTag, chunks[i]), AiTextEffort.Low, maxTokens, cancellationToken).ConfigureAwait(false);
                notes.Add($"Part {i + 1}:\n{note}");
            }

            var next = SplitText(notes, budget);
            if (next.Count >= chunks.Count)
                throw new AiProviderException(AiProviderError.TooLong, null, client.Model) { Kind = client.Kind };
            chunks = next;
        }

        return CleanSummary(await client.CompleteAsync("summary", MailTextPrompts.CombinedSummarySystem(languageCode),
            MailTextPrompts.Block(MailTextPrompts.EmailTag, chunks[0]), AiTextEffort.Low, maxTokens, cancellationToken).ConfigureAwait(false));
    }

    public async Task<MailTextTranslation> TranslateAsync(Guid providerId, IReadOnlyList<MailContentSegment> segments, string? sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLanguage);
        using var client = await providers.CreateClientAsync(providerId, cancellationToken).ConfigureAwait(false);
        var source = string.IsNullOrWhiteSpace(sourceLanguage)
            ? await DetectLanguageAsync(client, segments, cancellationToken).ConfigureAwait(false)
            : sourceLanguage;

        var translated = new Dictionary<string, string>(StringComparer.Ordinal);
        var retry = new List<MailContentSegment>();
        AiProviderException? lastError = null;

        foreach (var batch in CreateBatches(segments, client.Budget))
        {
            var answer = await TranslateBatchAsync(client, batch, source, targetLanguage, cancellationToken).ConfigureAwait(false);
            lastError = answer.Error ?? lastError;
            foreach (var segment in batch)
            {
                if (answer.Translations.TryGetValue(segment.Id, out var text) && Accept(segment.Text, text) is { } accepted)
                    translated[segment.Id] = accepted;
                else if (batch.Count > 1)
                    retry.Add(segment);
            }
        }

        // A segment that failed in a batch gets one request alone; a one-segment batch would only send the same request
        // again. A model that keeps failing (a thinking model that never gets to the answer, a format it cannot follow)
        // is not asked once per segment.
        var consecutiveFailures = 0;
        foreach (var segment in retry)
        {
            if (consecutiveFailures >= MaximumConsecutiveRetryFailures)
                break;

            var answer = await TranslateBatchAsync(client, [segment], source, targetLanguage, cancellationToken).ConfigureAwait(false);
            lastError = answer.Error ?? lastError;
            if (answer.Translations.TryGetValue(segment.Id, out var text) && Accept(segment.Text, text) is { } accepted)
            {
                translated[segment.Id] = accepted;
                consecutiveFailures = 0;
            }
            else
            {
                consecutiveFailures++;
            }
        }

        if (translated.Count == 0 && segments.Count > 0)
            throw lastError ?? new AiProviderException(AiProviderError.InvalidResponse, null, client.Model) { Kind = client.Kind, Detail = AiProviderErrorDetail.TranslationFormat };

        // A mail that came back without one translated paragraph is a failure, not a translation with a notice.
        var untranslated = CountUntranslated(segments, translated, source, targetLanguage);
        if (untranslated > 0 && untranslated == segments.Count(static segment => HasWords(segment.Text)))
            throw new AiProviderException(AiProviderError.InvalidResponse, null, client.Model) { Kind = client.Kind, Detail = AiProviderErrorDetail.TranslationFormat };

        var result = new MailTranslationResult(
            source ?? UndeterminedLanguage,
            [.. segments.Select(segment => new MailTranslation(segment.Id, translated.TryGetValue(segment.Id, out var text) ? text : segment.Text))]);
        return new MailTextTranslation(result, untranslated);
    }

    /// <summary>
    /// Segments with words that kept their text. When the source language is known and differs from the target, a
    /// segment copied unchanged was not translated. When it is not known, copied text counts only when most of the
    /// mail came back unchanged, since a line already in the target language is copied on purpose.
    /// </summary>
    private static int CountUntranslated(IReadOnlyList<MailContentSegment> segments, Dictionary<string, string> translated, string? source, string target)
    {
        var withWords = segments.Where(static segment => HasWords(segment.Text)).ToList();
        var failed = withWords.Count(segment => !translated.ContainsKey(segment.Id));
        if (source is not null && string.Equals(LanguagePart(source), LanguagePart(target), StringComparison.OrdinalIgnoreCase))
            return failed;

        var copied = withWords.Count(segment => translated.TryGetValue(segment.Id, out var text) &&
                                                string.Equals(Whitespace().Replace(text, " ").Trim(), Whitespace().Replace(segment.Text, " ").Trim(), StringComparison.Ordinal));
        return source is not null || copied * 2 > withWords.Count ? failed + copied : failed;
    }

    private static string LanguagePart(string code)
        => code.Split('-', '_')[0];

    private static bool HasWords(string text)
        => Word().Count(ProtectedMarker().Replace(text, " ")) >= 3;

    private static async Task<string?> DetectLanguageAsync(AiTextClient client, IReadOnlyList<MailContentSegment> segments, CancellationToken cancellationToken)
    {
        if (MailTextLanguage.Detect(string.Join('\n', segments.Select(static segment => ProtectedMarker().Replace(segment.Text, " ")))) is { } known)
            return known;

        var sample = new StringBuilder();
        foreach (var segment in segments)
        {
            var text = Whitespace().Replace(ProtectedMarker().Replace(segment.Text, " "), " ").Trim();
            if (text.Length == 0)
                continue;
            sample.Append(text).Append('\n');
            if (sample.Length >= LanguageSampleCharacters)
                break;
        }

        if (sample.Length == 0)
            return null;

        try
        {
            var answer = await client.CompleteAsync("language", MailTextPrompts.LanguageSystem,
                MailTextPrompts.Block(MailTextPrompts.EmailTag, sample.ToString(0, Math.Min(sample.Length, LanguageSampleCharacters))),
                AiTextEffort.Low, Math.Min(client.Budget.MaxOutputTokens, 2_048), cancellationToken).ConfigureAwait(false);
            return MailTextPrompts.ParseLanguageCode(answer);
        }
        catch (AiProviderException exception) when (exception.Error is AiProviderError.Refused or AiProviderError.InvalidResponse ||
                                                     exception is { Error: AiProviderError.TooLong, Detail: AiProviderErrorDetail.None })
        {
            // The translation still runs, without the source language named.
            return null;
        }
    }

    public async Task<string> RewriteAsync(string html, string mode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        var systemPrompt = MailTextPrompts.RewriteSystem(mode);
        using var client = await providers.CreateWritingToolsClientAsync(cancellationToken).ConfigureAwait(false);

        var draft = ProtectedDraft.Create(html);
        if (draft.Text.Length > client.Budget.RewriteCharacters)
            throw new AiProviderException(AiProviderError.TooLong, null, client.Model) { Kind = client.Kind, Detail = AiProviderErrorDetail.DraftLimit };

        var maxTokens = Math.Min(client.Budget.MaxOutputTokens, draft.Text.Length / 2 + 4_096);
        var answer = await client.CompleteAsync("rewrite", systemPrompt, MailTextPrompts.Block(MailTextPrompts.DraftTag, draft.Text), AiTextEffort.Medium, maxTokens, cancellationToken).ConfigureAwait(false);

        var allowed = MailHtmlText.GetReferencedUrls(html);
        var rewritten = ToHtmlAnswer(answer, allowed, MailHtmlText.ToReadableText(draft.Text));
        if (string.IsNullOrWhiteSpace(KeepMarkerBlock().Replace(rewritten, string.Empty)))
            throw new AiProviderException(AiProviderError.InvalidResponse, null, client.Model) { Kind = client.Kind };

        // The answer may only point where the draft already did, and must keep every link and image of it. A changed
        // link or an added remote image (from the model or from instructions hidden in the draft) would go out unseen
        // in the user's mail; a dropped one is content the user did not ask to remove.
        var restored = draft.Restore(rewritten);
        var used = MailHtmlText.GetReferencedUrls(restored);
        if (used.Any(url => !allowed.Contains(url) && !IsLocalReference(url)) || allowed.Any(url => !used.Contains(url)))
            throw new AiProviderException(AiProviderError.InvalidResponse, null, client.Model) { Kind = client.Kind, Detail = AiProviderErrorDetail.RewriteChangedLinks };

        // Small models sometimes describe the rewrite ("The draft has been revised…") instead of writing it.
        if (IsMuchShorter(draft.Text, rewritten, mode))
            throw new AiProviderException(AiProviderError.InvalidResponse, null, client.Model) { Kind = client.Kind, Detail = AiProviderErrorDetail.RewriteIncomplete };

        // Small models also answer in English about a draft in another language.
        var draftLanguage = MailTextLanguage.Detect(MailHtmlText.ToReadableText(draft.Text));
        var rewrittenLanguage = MailTextLanguage.Detect(MailHtmlText.ToReadableText(rewritten));
        if (draftLanguage is not null && rewrittenLanguage is not null && draftLanguage != rewrittenLanguage)
            throw new AiProviderException(AiProviderError.InvalidResponse, null, client.Model) { Kind = client.Kind, Detail = AiProviderErrorDetail.RewriteLanguageChanged };

        return restored;
    }

    private static bool IsMuchShorter(string draftHtml, string rewrittenHtml, string mode)
    {
        var before = MailHtmlText.ToReadableText(KeepMarkerBlock().Replace(draftHtml, string.Empty)).Trim().Length;
        var after = MailHtmlText.ToReadableText(KeepMarkerBlock().Replace(rewrittenHtml, string.Empty)).Trim().Length;
        var smallest = string.Equals(mode, "shorter", StringComparison.OrdinalIgnoreCase) ? 0.2 : 0.5;
        return before >= 200 && after < before * smallest;
    }

    private static bool IsLocalReference(string url)
        => url.StartsWith('#') || url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase);

    private static async Task<TranslationAnswer> TranslateBatchAsync(
        AiTextClient client,
        IReadOnlyList<MailContentSegment> batch,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        var input = new StringBuilder();
        foreach (var segment in batch)
            input.Append("[[").Append(segment.Id).Append("]]\n").Append(segment.Text.Trim()).Append('\n');

        var characters = batch.Sum(static segment => segment.Text.Length);
        var maxTokens = Math.Min(client.Budget.MaxOutputTokens, characters + 2_048);
        var system = MailTextPrompts.TranslationSystem(sourceLanguage, targetLanguage);
        try
        {
            var answer = await client.CompleteAsync("translation", system,
                MailTextPrompts.Block(MailTextPrompts.SegmentsTag, input.ToString().TrimEnd()), AiTextEffort.Low, maxTokens, cancellationToken).ConfigureAwait(false);
            return ParseTranslation(answer, batch);
        }
        catch (AiProviderException exception) when (exception.Error is AiProviderError.Refused or AiProviderError.InvalidResponse ||
                                                     exception is { Error: AiProviderError.TooLong, Detail: AiProviderErrorDetail.None })
        {
            // Only this batch is lost. A model that reasons until its limit fails the same way on every request, so
            // that error is not caught.
            return new TranslationAnswer(new Dictionary<string, string>(StringComparer.Ordinal), exception);
        }
    }

    private static TranslationAnswer ParseTranslation(string answer, IReadOnlyList<MailContentSegment> batch)
    {
        var ids = batch.Select(static segment => segment.Id).ToHashSet(StringComparer.Ordinal);
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        var unassigned = new List<string>();
        string? currentId = null;
        var current = new StringBuilder();

        foreach (var raw in answer.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (SegmentIdLine().Match(line) is { Success: true } idMatch && ids.Contains(idMatch.Groups["id"].Value))
            {
                Flush();
                currentId = idMatch.Groups["id"].Value;
                if (!LanguageLine().IsMatch(idMatch.Groups["rest"].Value))
                    current.Append(idMatch.Groups["rest"].Value);
                continue;
            }

            // Small models wrap the answer in a fence, echo the block tags or write a language line nobody asked for:
            // none of it belongs to a segment.
            if (FrameLine().IsMatch(line))
            {
                Flush();
                continue;
            }

            if (LanguageLine().IsMatch(line))
                continue;

            if (currentId is not null)
                current.Append('\n').Append(line);
            else if (line.Trim().Length > 0)
                unassigned.Add(line.Trim());
        }

        Flush();

        // Without any id line: one segment is the whole answer, and as many lines as segments are the segments in order.
        if (translations.Count == 0 && unassigned.Count > 0)
        {
            if (batch.Count == 1)
                translations[batch[0].Id] = Clean(string.Join('\n', unassigned));
            else if (unassigned.Count == batch.Count)
            {
                for (var i = 0; i < batch.Count; i++)
                    translations[batch[i].Id] = Clean(unassigned[i]);
            }
        }

        return new TranslationAnswer(translations, null);

        void Flush()
        {
            if (currentId is not null)
                translations.TryAdd(currentId, Clean(current.ToString()));
            currentId = null;
            current.Clear();
        }

        static string Clean(string text) => TrailingNote().Replace(text, string.Empty).Trim();
    }

    /// <summary>
    /// The translation to use, or null. Markers the model moved, dropped or broke are put back in a form the content
    /// layer accepts (a dropped pair comes back empty at the end), so a translated text is not thrown away for its
    /// formatting. Extra lines are a model's own notes.
    /// </summary>
    private static string? Accept(string original, string translation)
    {
        if ((translation.Length == 0 && !string.IsNullOrWhiteSpace(original)) || LanguageLine().IsMatch(translation) || EchoesPrompt(original, translation))
            return null;

        var repaired = RepairMarkers(original, translation).Trim();
        if (repaired.Length == 0 && !string.IsNullOrWhiteSpace(original))
            return null;

        return TextLineCount(repaired) <= Math.Max(TextLineCount(original), 1) ? repaired : null;
    }

    /// <summary>Small models sometimes answer a part with a line of the instructions or of the example instead of its translation.</summary>
    private static bool EchoesPrompt(string original, string translation)
        => PromptEcho().Matches(translation).Any(match => !original.Contains(match.Value, StringComparison.OrdinalIgnoreCase));

    private static string RepairMarkers(string original, string translation)
    {
        var expected = ProtectedMarker().Matches(original).Select(static match => match.Value).ToList();
        var remaining = expected.GroupBy(static marker => marker, StringComparer.Ordinal).ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);

        // Whole markers the original has are kept (as many times as it has them); anything else that looks like a
        // marker, whole or broken such as "/i1⟧", is removed.
        var text = MarkerPiece().Replace(translation, match =>
        {
            if (remaining.TryGetValue(match.Value, out var count) && count > 0)
            {
                remaining[match.Value] = count - 1;
                return match.Value;
            }

            return string.Empty;
        });

        // A pair whose closing marker comes first, or that lost one half, is removed and put back empty at the end.
        foreach (var opening in expected.Where(static marker => !marker.StartsWith("⟦/", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            var closing = "⟦/" + opening[1..];
            if (!expected.Contains(closing, StringComparer.Ordinal))
                continue;

            var start = text.IndexOf(opening, StringComparison.Ordinal);
            var end = text.IndexOf(closing, StringComparison.Ordinal);
            if (start >= 0 && end > start)
                continue;

            if (start >= 0)
                text = text.Remove(start, opening.Length);
            end = text.IndexOf(closing, StringComparison.Ordinal);
            if (end >= 0)
                text = text.Remove(end, closing.Length);
            remaining[opening] = 1;
            remaining[closing] = 1;
        }

        var missing = new StringBuilder();
        foreach (var marker in expected)
        {
            if (remaining.TryGetValue(marker, out var count) && count > 0)
            {
                missing.Append(marker);
                remaining[marker] = count - 1;
            }
        }

        return missing.Length == 0 ? text : text.TrimEnd() + missing;
    }

    private static int TextLineCount(string text)
        => text.Split('\n').Count(static line => !string.IsNullOrWhiteSpace(line));

    private static IEnumerable<List<MailContentSegment>> CreateBatches(IReadOnlyList<MailContentSegment> segments, AiTextBudget budget)
    {
        var batch = new List<MailContentSegment>();
        var characters = 0;
        foreach (var segment in segments)
        {
            if (batch.Count > 0 && (characters + segment.Text.Length > budget.TranslationCharacters || batch.Count >= budget.TranslationSegments))
            {
                yield return batch;
                batch = [];
                characters = 0;
            }

            batch.Add(segment);
            characters += segment.Text.Length;
        }

        if (batch.Count > 0)
            yield return batch;
    }

    /// <summary>Joins the texts into chunks of at most <paramref name="budget"/> characters, splitting a longer text at a line or word break.</summary>
    private static List<string> SplitText(IEnumerable<string> texts, int budget)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var raw in texts)
        {
            var text = raw.Trim();
            while (text.Length > 0)
            {
                var room = budget - current.Length - (current.Length > 0 ? 2 : 0);
                if (room <= 0 || (current.Length > 0 && text.Length > room && text.Length <= budget))
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                    continue;
                }

                var length = Math.Min(text.Length, room);
                if (length < text.Length)
                {
                    var split = text.LastIndexOfAny(['\n', ' '], length - 1, length);
                    if (split >= length / 2)
                        length = split + 1;
                }

                if (current.Length > 0)
                    current.Append("\n\n");
                current.Append(text[..length].TrimEnd());
                text = text[length..].TrimStart();
            }
        }

        if (current.Length > 0)
            chunks.Add(current.ToString());
        return chunks;
    }

    /// <summary>The summary is shown as plain wrapped text on every head, so Markdown a model adds anyway is removed.</summary>
    private static string CleanSummary(string summary)
    {
        var lines = StripCodeFence(summary)
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Split('\n')
            .Select(static line => MarkdownBullet().Replace(MarkdownHeading().Replace(line.TrimEnd('\r'), string.Empty), "• "))
            .Select(static line => MarkdownEmphasis().Replace(line, "$1"));
        return MultipleBlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    /// <summary>
    /// The model's answer as HTML for the composer: wrappers models add (a preamble, a code fence, the draft tags, a
    /// whole document) are removed, and an answer without block structure is plain text or Markdown whose lines,
    /// lists, bold text and links become HTML.
    /// </summary>
    private static string ToHtmlAnswer(string answer, HashSet<string> draftUrls, string draftText)
    {
        var text = answer.Trim();
        if (FencedBlock().Match(text) is { Success: true } fence && fence.Index <= 300 && text.Length - fence.Index - fence.Length <= 300)
            text = fence.Groups["body"].Value.Trim();

        text = DraftOpening().Replace(text, string.Empty, 1);
        if (Preamble().Match(text) is { Success: true } preamble && !draftText.Contains(preamble.Value.Trim().TrimEnd(':').TrimEnd(), StringComparison.OrdinalIgnoreCase))
            text = text[preamble.Length..];
        text = DraftClosing().Replace(text, string.Empty, 1);
        text = DocumentWrapper().Replace(text, string.Empty).Trim();

        if (BlockTag().IsMatch(KeepMarkerBlock().Replace(text, string.Empty)))
            return text;

        var html = new StringBuilder();
        var inList = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = TrailingBreak().Replace(raw.TrimEnd('\r'), string.Empty);
            var bullet = MarkdownBullet().Match(line);
            if (inList && !bullet.Success)
            {
                html.Append("</ul>");
                inList = false;
            }

            if (line.Trim().Length == 0)
                html.Append("<div><br></div>");
            else if (KeepMarkerBlock().IsMatch(line) && KeepMarkerBlock().Replace(line, string.Empty).Trim().Length == 0)
                html.Append(line.Trim());
            else if (bullet.Success)
            {
                if (!inList)
                    html.Append("<ul>");
                inList = true;
                html.Append("<li>").Append(InlineHtml(line[bullet.Length..], draftUrls)).Append("</li>");
            }
            else
                html.Append("<div>").Append(InlineHtml(MarkdownHeading().Replace(line, string.Empty), draftUrls)).Append("</div>");
        }

        if (inList)
            html.Append("</ul>");
        return html.ToString();
    }

    /// <summary>One line of a plain answer: inline tags the model kept stay, the rest is text with Markdown links and bold.</summary>
    private static string InlineHtml(string line, HashSet<string> draftUrls)
    {
        var html = new StringBuilder();
        var position = 0;
        foreach (Match tag in InlineTag().Matches(line))
        {
            html.Append(TextToHtml(line[position..tag.Index], draftUrls)).Append(tag.Value);
            position = tag.Index + tag.Length;
        }

        return html.Append(TextToHtml(line[position..], draftUrls)).ToString();
    }

    // Runs on encoded text, so an address cannot hold a quote; the rewrite's URL check still applies to every link.
    private static string TextToHtml(string text, HashSet<string> draftUrls)
    {
        var encoded = text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
        encoded = Autolink().Replace(encoded, static match =>
            $"<a href=\"{match.Groups["url"].Value}\">{(match.Groups["url"].Value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? match.Groups["url"].Value[7..] : match.Groups["url"].Value)}</a>");
        encoded = MarkdownLink().Replace(encoded, "<a href=\"$2\">$1</a>");
        encoded = BareUrl().Replace(encoded, match => draftUrls.Contains(WebUtility.HtmlDecode(match.Value))
            ? $"<a href=\"{match.Value}\">{match.Value}</a>"
            : match.Value);
        return MarkdownBold().Replace(encoded, "<b>$1</b>");
    }

    private static string StripCodeFence(string text)
    {
        var match = CodeFence().Match(text);
        return match.Success ? match.Groups["body"].Value : text;
    }

    private sealed record TranslationAnswer(Dictionary<string, string> Translations, AiProviderException? Error);

    /// <summary>
    /// The draft as the model sees it: the signature and quoted history replaced by ⟦keepN⟧ markers and inline image
    /// data by short references, put back unchanged in the answer. The content layer finds most of them; a plain
    /// quote introduced by "… wrote:", an RFC "-- " signature and the separator line before kept history are added here.
    /// </summary>
    private sealed partial class ProtectedDraft
    {
        private readonly List<string> _regions;
        private readonly List<string> _images;

        private ProtectedDraft(string text, List<string> regions, List<string> images)
        {
            Text = text;
            _regions = regions;
            _images = images;
        }

        public string Text { get; }

        public static ProtectedDraft Create(string html)
        {
            var document = new MailTextTools().OpenTextParts(html, new TextPartOptions { Sections = ContentSections.All });
            var regions = TrimmedContent.Find(document.Document, true, true).Regions
                .Where(static region => region.Parent < 0 && region.Nodes.Count > 0 && region.Nodes[0].Parent is not null)
                .ToList();

            for (var i = 0; i < regions.Count; i++)
            {
                var nodes = regions[i].Nodes;
                var first = nodes[0];
                var last = nodes[^1];
                first.Parent!.InsertBefore(document.Document.CreateComment(StartComment(i)), first);
                var end = document.Document.CreateComment(EndComment(i));
                if (last.NextSibling is { } next)
                    last.Parent!.InsertBefore(end, next);
                else
                    last.Parent!.AppendChild(end);
            }

            var text = document.ToHtml();
            var kept = new List<string>(regions.Count);
            for (var i = 0; i < regions.Count; i++)
            {
                var start = text.IndexOf($"<!--{StartComment(i)}-->", StringComparison.Ordinal);
                var endMarker = $"<!--{EndComment(i)}-->";
                var end = start < 0 ? -1 : text.IndexOf(endMarker, start, StringComparison.Ordinal);
                if (start < 0 || end < 0)
                    throw new InvalidOperationException("The draft's protected regions could not be marked.");

                var contentStart = start + StartComment(i).Length + 7;
                kept.Add(text[contentStart..end]);
                text = string.Concat(text.AsSpan(0, start), $"<div>{KeepMarker(i)}</div>", text.AsSpan(end + endMarker.Length));
            }

            text = ProtectTail(text, kept, FindQuotedHistory);
            text = ProtectTail(text, kept, FindSignature);
            text = ProtectSeparators(text, kept);

            var images = new List<string>();
            text = EmbeddedImageData().Replace(text, match =>
            {
                images.Add(match.Value);
                return ImageReference(images.Count - 1);
            });

            return new ProtectedDraft(text, kept, images);
        }

        public string Restore(string rewritten)
        {
            var text = rewritten;
            for (var i = _images.Count - 1; i >= 0; i--)
                text = text.Replace(ImageReference(i), _images[i], StringComparison.Ordinal);

            // Each region goes back exactly once: where the model left its marker, or at the end when it dropped it.
            var missing = new StringBuilder();
            for (var i = 0; i < _regions.Count; i++)
            {
                // Small models sometimes close the marker with a lookalike bracket.
                var marker = $@"[⟦〚\[]{{1,2}}keep{i + 1}[⟧⟩〛\]]{{1,2}}";
                var region = _regions[i];
                var placed = false;
                text = Regex.Replace(text, $@"<(div|p)\b[^>]*>\s*{marker}\s*</\1>|{marker}", _ =>
                {
                    if (placed)
                        return string.Empty;
                    placed = true;
                    return region;
                }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

                if (!placed)
                    missing.Append(region);
            }

            return text + missing;
        }

        /// <summary>
        /// Moves the part of the draft that <paramref name="find"/> locates, up to the next kept region or the end,
        /// into a new kept region. The part may close elements it did not open; the answer's HTML is sanitized later.
        /// </summary>
        private static string ProtectTail(string text, List<string> kept, Func<string, int> find)
        {
            var start = find(text);
            if (start < 0)
                return text;

            var end = KeepMarkerBlock().Matches(text).FirstOrDefault(match => match.Index >= start)?.Index ?? text.Length;
            var region = text[start..end];
            if (region.Contains("⟦keep", StringComparison.Ordinal) || MailHtmlText.ToReadableText(region).Trim().Length == 0)
                return text;

            kept.Add(region);
            return string.Concat(text.AsSpan(0, start), $"<div>{KeepMarker(kept.Count - 1)}</div>", text.AsSpan(end));
        }

        /// <summary>The start of the "On …, X wrote:" line of the last blockquote that ends the draft's own text.</summary>
        private static int FindQuotedHistory(string text)
        {
            var visible = KeepMarkerBlock().Replace(text, string.Empty);
            var close = visible.LastIndexOf("</blockquote>", StringComparison.OrdinalIgnoreCase);
            if (close < 0 || MailHtmlText.ToReadableText(visible[(close + 13)..]).Trim().Length > 0)
                return -1;

            var quote = LastOpeningBlockquote(text);
            if (quote < 0)
                return -1;

            // The header line may also open the quote itself.
            if (QuoteHeader().IsMatch(text.AsSpan(quote, Math.Min(400, text.Length - quote))))
                return quote;

            var window = Math.Max(0, quote - 400);
            var wrote = QuoteHeader().Matches(text[window..quote]).LastOrDefault();
            if (wrote is null)
                return -1;

            var headerAt = window + wrote.Index;
            var boundary = LineStart().Matches(text[..headerAt]).LastOrDefault();
            return boundary is null ? quote : boundary.Index + (boundary.Value.StartsWith("<br", StringComparison.OrdinalIgnoreCase) ? boundary.Length : 0);
        }

        private static int LastOpeningBlockquote(string text)
        {
            var last = -1;
            var depth = 0;
            var outermost = -1;
            foreach (Match tag in BlockquoteTag().Matches(text))
            {
                if (tag.Value[1] == '/')
                {
                    depth = Math.Max(0, depth - 1);
                    continue;
                }

                if (depth == 0)
                    outermost = tag.Index;
                depth++;
                last = outermost;
            }

            return last;
        }

        /// <summary>The start of the last "-- " line, the usual start of a signature.</summary>
        private static int FindSignature(string text)
        {
            var match = SignatureDelimiter().Matches(text).LastOrDefault();
            return match is null ? -1 : match.Index;
        }

        /// <summary>A separator line right before a kept region belongs to it.</summary>
        private static string ProtectSeparators(string text, List<string> kept)
            => SeparatorBeforeKeep().Replace(text, match =>
            {
                var index = int.Parse(match.Groups["index"].Value, System.Globalization.CultureInfo.InvariantCulture) - 1;
                kept[index] = match.Groups["separator"].Value + kept[index];
                return $"<div>{KeepMarker(index)}</div>";
            });

        private static string StartComment(int index) => $"wino-keep-start-{index + 1}";
        private static string EndComment(int index) => $"wino-keep-end-{index + 1}";
        private static string KeepMarker(int index) => $"⟦keep{index + 1}⟧";
        private static string ImageReference(int index) => $"wino-inline-image-{index + 1}";

        [GeneratedRegex(@"data:image/[a-z0-9.+-]+;base64,[a-z0-9+/=\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex EmbeddedImageData();

        [GeneratedRegex(@"</?blockquote\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex BlockquoteTag();

        [GeneratedRegex(@"\b(?:wrote|a écrit|schrieb|escribió|ha scritto|schreef|napisał|написал)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex QuoteHeader();

        [GeneratedRegex(@"<(?:div|p)\b[^>]*>|<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex LineStart();

        [GeneratedRegex(@"(?:<(?:div|p)\b[^>]*>|(?<=<br\s*/?>)|(?<=\n)|^)[ \t]*--(?:[ \t]|&nbsp;| )*(?=<br\s*/?>|</(?:div|p)>|\r?\n)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex SignatureDelimiter();

        [GeneratedRegex(@"(?<separator>(?:<div\b[^>]*>\s*)?<hr\b[^>]*>(?:\s*</div>)?\s*)<div>⟦keep(?<index>\d+)⟧</div>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex SeparatorBeforeKeep();
    }

    // Also "**[[id]]**", "[[id]]:", and the "[[id]" or "[id]" that small models write.
    [GeneratedRegex(@"^\s*(?:\*\*|__)?\[{1,2}\s*(?<id>[A-Za-z0-9_-]+)\s*\]{1,2}(?:\*\*|__)?:?(?:\*\*|__)?[ \t]?(?<rest>.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentIdLine();

    [GeneratedRegex(@"^\s*(?:```.*|</?(?:segments|email|draft)>)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FrameLine();

    [GeneratedRegex(@"\n\s*\n\s*[(*_\[]*(?:note|notes|translator'?s? notes?|translation notes?)\b.*\z", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingNote();

    [GeneratedRegex(@"^\s*\**LANGUAGE\**\s*:\s*[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})?\s*\.?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageLine();

    [GeneratedRegex(@"⟦/?[ip]\d+⟧", RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedMarker();

    [GeneratedRegex(@"\[\[|\(translation of part|\bmarkers? such as\b|\bevery \[\[id\]\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptEcho();

    [GeneratedRegex(@"⟦/?[ip]\d+⟧|⟦/?[ip]\d+(?!\d)|(?<![⟦\w/])/?[ip]\d+⟧", RegexOptions.CultureInvariant)]
    private static partial Regex MarkerPiece();

    [GeneratedRegex(@"\p{L}{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^\s*```[A-Za-z0-9_-]*[ \t]*\r?\n(?<body>.*?)\r?\n?```\s*$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CodeFence();

    [GeneratedRegex(@"(?:^|\n)[ \t]*```[A-Za-z0-9_-]*[ \t]*\r?\n(?<body>.*?)\r?\n[ \t]*```[ \t]*(?=\r?\n|$)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"\A[^<\n⟦]{1,200}:[ \t]*\r?\n", RegexOptions.CultureInvariant)]
    private static partial Regex Preamble();

    [GeneratedRegex(@"\A\s*<draft>\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DraftOpening();

    [GeneratedRegex(@"\s*</draft>\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DraftClosing();

    [GeneratedRegex(@"<!DOCTYPE[^>]*>|</?html\b[^>]*>|<head\b[^>]*>.*?</head>|</?body\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DocumentWrapper();

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownHeading();

    [GeneratedRegex(@"\*\*(?=\S)(.+?)(?<=\S)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBold();

    [GeneratedRegex(@"(?<![\w*_])[*_](?=\S)([^*_\n]+?)(?<=\S)[*_](?![\w*_])", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownEmphasis();

    [GeneratedRegex(@"\[([^\]\n]+)\]\((https?://[^\s()""]+|mailto:[^\s()""]+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"&lt;(?<url>(?:https?://|mailto:)[^\s""]+?)&gt;", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Autolink();

    [GeneratedRegex(@"(?<![=""'>/\w])https?://[^\s<""]+?(?=[.,;:!?)]*(?:\s|$|<))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareUrl();

    [GeneratedRegex(@"<(?:div|p)\b[^>]*>\s*⟦keep\d+⟧\s*</(?:div|p)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeepMarkerBlock();

    [GeneratedRegex(@"</?(?:address|article|blockquote|center|dd|div|dl|dt|figure|footer|h[1-6]|header|hr|li|ol|p|pre|section|table|tbody|td|tfoot|th|thead|tr|ul)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockTag();

    [GeneratedRegex(@"</?(?:a|abbr|b|big|br|code|em|font|i|img|s|small|span|strike|strong|sub|sup|u)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineTag();

    [GeneratedRegex(@"(?:\s*<br\s*/?>)+\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBreak();

    [GeneratedRegex(@"^\s*[-*•]\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBullet();

    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultipleBlankLines();
}

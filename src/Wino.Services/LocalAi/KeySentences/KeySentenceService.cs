#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Wino.AI;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.LocalAi;
using Wino.Mail.Contracts.Content;
using Wino.Mail.Contracts.Intelligence;
using Wino.Services.ContentProcessing;
using Wino.Services.Extensions;

namespace Wino.Services.LocalAi.KeySentences;

/// <summary>
/// Key sentences of the open message, found on this device by <see cref="KeySentenceExtractor"/>. A body given as HTML
/// becomes the current-message text of the content projection (quotes, signatures and hidden preheaders removed), and
/// the offsets of the result then index that text. The dates, amounts, places and codes the on-device model stored for
/// the message add weight to the sentences that hold them; nothing is analysed or stored here.
/// </summary>
public sealed class KeySentenceService : IKeySentenceService
{
    private static readonly string NewsletterLabel = MailSmartLabel.Newsletter.ToString();

    private readonly IPreferencesService _preferences;
    private readonly IMailContentProjector _projector;
    private readonly IMailIntelligenceStore _store;
    private readonly ILogger _logger = Log.ForContext<KeySentenceService>();

    public KeySentenceService(IPreferencesService preferences, IMailContentProjector projector, IMailIntelligenceStore store)
    {
        _preferences = preferences;
        _projector = projector;
        _store = store;
    }

    public async Task<IReadOnlyList<KeySentence>> ExtractAsync(KeySentenceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_preferences.IsKeySentencesEnabled || string.IsNullOrWhiteSpace(request.PlainText))
            return [];

        // Everything below runs on the thread pool: the caller is usually the UI thread.
        return await Task.Run(async () =>
        {
            var stored = await ReadStoredAsync(request, cancellationToken).ConfigureAwait(false);
            if (stored.IsJunkOrNewsletter)
                return [];

            cancellationToken.ThrowIfCancellationRequested();
            if (!KeySentenceExtractor.IsMarkup(request.PlainText))
                return KeySentenceExtractor.Extract(request.PlainText, stored.Spans);

            var text = HtmlToSentenceText(request.PlainText);
            if (text.Length == 0)
                return [];

            cancellationToken.ThrowIfCancellationRequested();
            var sentences = KeySentenceExtractor.Extract(text, stored.Spans);
            if (sentences.Count == 0)
                return sentences;

            cancellationToken.ThrowIfCancellationRequested();
            return AsWritten(sentences, request.PlainText);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The current-message text of the content projection, as the reader's summary and the classifier read it, with
    /// only the blocks that hold a sentence. In the projection every line is a block of the HTML (a paragraph, a table
    /// row, a heading, a link set on its own line); the extractor would read a table row as a sentence or join a line
    /// to the next block, so blocks are separated by blank lines and the blocks with no sentence end at all (table
    /// rows, headings, buttons, addresses) are left out. A line that continues the one before (it starts in lower case,
    /// the one before ends with a comma, or a long line without an end is followed by text that ends a sentence, as in
    /// a plain-text mail broken by the sender's client) stays in its block.
    /// </summary>
    private string HtmlToSentenceText(string html)
    {
        if (!MailContentProjectorExtensions.CanProjectRenderedHtml(html))
            return string.Empty;

        string normalized;
        try
        {
            normalized = _projector.Project(html, MailContentProjectionProfile.Inference).Projection.NormalizedText;
        }
        catch (Exception ex)
        {
            // The exception type only: a parser message could quote the mail.
            _logger.Warning("Key sentences: the message could not be read as text ({Error}).", ex.GetType().Name);
            return string.Empty;
        }

        var blocks = new List<List<string>>();
        string? previous = null;
        foreach (var raw in normalized.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0)
            {
                previous = null;
                continue;
            }

            if (previous is not null && Continues(previous, line))
                blocks[^1].Add(line);
            else
                blocks.Add([line]);
            previous = line;
        }

        return string.Join("\n\n", blocks.Where(static block => block.Any(HasSentenceEnd)).Select(static block => string.Join('\n', block)));
    }

    private static bool Continues(string previous, string line)
        => char.IsLower(line[0]) ||
           previous.EndsWith(',') ||
           (previous.Length >= 60 && !EndsSentence(previous) && HasSentenceEnd(line));

    private static bool EndsSentence(string line)
        => line.TrimEnd('»', '"', '”', ')', ' ', ' ') is { Length: > 0 } text && text[^1] is '.' or '!' or '?' or '…' or ':' or ';';

    /// <summary>A sentence ends somewhere in the line: a stop followed by a space, or a stop or colon at its end. "49.99" is not one.</summary>
    private static bool HasSentenceEnd(string line)
    {
        if (EndsSentence(line))
            return true;

        for (var i = 0; i + 1 < line.Length; i++)
        {
            if (line[i] is '.' or '!' or '?' or '…' && char.IsWhiteSpace(line[i + 1]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The sentences as the message writes them. The projection drops the space French puts before "?", ":" and "!",
    /// so each sentence is looked up in the plain text of the HTML (which keeps it) with whitespace ignored, and that
    /// text is shown; a sentence not found there (a link address written into it, for example) keeps the projection's text.
    /// </summary>
    private IReadOnlyList<KeySentence> AsWritten(IReadOnlyList<KeySentence> sentences, string html)
    {
        string readable;
        try
        {
            readable = MailHtmlText.ToPlainText(html);
        }
        catch (Exception ex)
        {
            _logger.Warning("Key sentences: the message text could not be read again ({Error}).", ex.GetType().Name);
            return sentences;
        }

        var compact = new StringBuilder(readable.Length);
        var origin = new List<int>(readable.Length);
        for (var i = 0; i < readable.Length; i++)
        {
            if (char.IsWhiteSpace(readable[i]))
                continue;
            compact.Append(readable[i]);
            origin.Add(i);
        }

        var haystack = compact.ToString();
        var result = new List<KeySentence>(sentences.Count);
        foreach (var sentence in sentences)
        {
            var needle = string.Concat(sentence.Text.Where(static c => !char.IsWhiteSpace(c)));
            var at = needle.Length == 0 ? -1 : haystack.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0)
            {
                result.Add(sentence);
                continue;
            }

            var written = readable[origin[at]..(origin[at + needle.Length - 1] + 1)];
            result.Add(sentence with { Text = CollapseLineBreaks(written) });
        }

        return result;
    }

    /// <summary>A run of whitespace with a line break or of several characters becomes one space; a single space or no-break space stays as written.</summary>
    private static string CollapseLineBreaks(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                builder.Append(text[i]);
                continue;
            }

            var end = i;
            while (end + 1 < text.Length && char.IsWhiteSpace(text[end + 1]))
                end++;
            builder.Append(end == i && text[i] is not ('\r' or '\n' or '\t') ? text[i] : ' ');
            i = end;
        }

        return builder.ToString();
    }

    /// <summary>What the classifier and the on-device model stored about the message. Nothing when it has no remote id.</summary>
    private async Task<StoredFacts> ReadStoredAsync(KeySentenceRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.MessageId) || !_store.DatabaseExists)
            return StoredFacts.None;

        try
        {
            var artifacts = await _store.GetClassificationArtifactsAsync(request.LocalAccountId, [request.MessageId], cancellationToken).ConfigureAwait(false);
            if (artifacts.TryGetValue(request.MessageId, out var artifact) && IsJunkOrNewsletter(artifact))
                return new StoredFacts(true, []);

            var insights = await _store.GetLocalInsightsAsync(request.LocalAccountId, request.MessageId, cancellationToken).ConfigureAwait(false);
            var analysis = insights?.Json is { Length: > 0 } json ? TextAnalysisJson.Deserialize(json) : null;
            return new StoredFacts(false, WinoAiSpans.From(analysis));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Without what was stored the sentences are still found, only without the model's facts.
            _logger.Warning("Key sentences: stored analysis unavailable ({Error}).", ex.GetType().Name);
            return StoredFacts.None;
        }
    }

    private static bool IsJunkOrNewsletter(ClassificationArtifact artifact)
        => LocalMailAction.Parse(artifact.LocalAction) is { IsPotentialJunk: true }
           || artifact.Labels.Any(static label => string.Equals(label, NewsletterLabel, StringComparison.OrdinalIgnoreCase));

    private readonly record struct StoredFacts(bool IsJunkOrNewsletter, IReadOnlyList<KeySpan> Spans)
    {
        public static StoredFacts None => new(false, []);
    }
}

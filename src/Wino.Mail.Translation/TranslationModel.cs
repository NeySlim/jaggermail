using Wino.Mail.Translation.Kernels;
using Wino.Mail.Translation.Marian;
using Wino.Mail.Translation.Text;

namespace Wino.Mail.Translation;

/// <summary>
/// One translation direction from a Firefox Translations model folder: model.*.intgemm.alphas.bin, lex.*.s2t.bin and
/// either one shared vocab.*.spm or srcvocab.*.spm and trgvocab.*.spm. Damaged files give an
/// <see cref="InvalidDataException"/>, missing ones a <see cref="FileNotFoundException"/>.
/// </summary>
internal sealed class TranslationModel : IDisposable
{
    /// <summary>
    /// Longer sentences are cut at a comma or similar before translation. Firefox cuts at 128 tokens (max-length-break);
    /// these small models already start repeating themselves on long enumerations below that.
    /// </summary>
    public const int MaxSentenceTokens = 64;

    // Log-probability gap (natural log) within which copying a lone capitalized word beats translating it.
    private const float NameMargin = 2f;

    // Decodings with a grown shortlist before falling back to the whole vocabulary.
    private const int ShortlistRetries = 3;

    private readonly TransformerModel _model;
    private readonly Shortlist _shortlist;
    private readonly SentencePiece _source;
    private readonly SentencePiece _target;
    private readonly bool _sharedVocabulary;
    private readonly int[] _allWords;

    public string From { get; }

    public string To { get; }

    public int BeamSize { get; init; } = 1;

    public KernelLevel Level
    {
        get => _model.Level;
        set => _model.Level = value;
    }

    public long SizeInBytes => _model.SizeInBytes + _shortlist.SizeInBytes;

    public TranslationModel(string directory, string from, string to)
    {
        From = from;
        To = to;
        var pair = from + to;
        var shared = Path.Combine(directory, $"vocab.{pair}.spm");
        _sharedVocabulary = File.Exists(shared);
        try
        {
            _source = new SentencePiece(File.ReadAllBytes(_sharedVocabulary ? shared : Path.Combine(directory, $"srcvocab.{pair}.spm")));
            _target = _sharedVocabulary ? _source : new SentencePiece(File.ReadAllBytes(Path.Combine(directory, $"trgvocab.{pair}.spm")));
            _shortlist = new Shortlist(Path.Combine(directory, $"lex.50.50.{pair}.s2t.bin"));
            _model = new TransformerModel(Path.Combine(directory, $"model.{pair}.intgemm.alphas.bin"));
        }
        catch (Exception e) when (e is not (InvalidDataException or IOException or UnauthorizedAccessException))
        {
            throw new InvalidDataException($"The translation model in {directory} is damaged: {e.Message}", e);
        }

        if (_target.VocabularySize != _model.Embedding.Outputs || _source.VocabularySize > _model.Embedding.Outputs)
        {
            _model.Dispose();
            throw new InvalidDataException($"The vocabularies in {directory} do not match the model.");
        }

        _allWords = [.. Enumerable.Range(0, _target.VocabularySize)];
    }

    /// <summary>Translates one sentence and puts back the markers that fall inside it (positions relative to the sentence).</summary>
    public string TranslateSentence(string sentence, IReadOnlyList<Marker> markers, CancellationToken cancellationToken)
    {
        // A sentence in capitals is translated in sentence case, then put back in capitals (same length, so positions hold).
        var shouting = IsShouting(sentence);
        var pieces = _source.Encode(shouting ? SentenceCase(sentence) : sentence);
        var protectedSpans = ProtectedSpans.Find(sentence);
        var all = new List<Marker>(markers);

        var ids = new List<int>(pieces.Count + 1);
        var tokenStarts = new List<int>(pieces.Count);
        foreach (var piece in pieces)
        {
            var start = piece.Start;
            while (start < piece.End && char.IsWhiteSpace(sentence[start]))
                start++;
            if (piece.Id == _source.UnknownId && protectedSpans.Exists(p => start < p.End && piece.End > p.Start))
                continue;
            if (piece.Id == _source.UnknownId)
            {
                // Text the vocabulary cannot represent (an emoji, a rare symbol) is kept as is and placed like a marker.
                all.Add(Literal(sentence, start, piece.End));
                continue;
            }

            ids.Add(piece.Id);
            tokenStarts.Add(start);
        }

        if (ids.Count == 0 || !HasWordsOutside(sentence, protectedSpans))
            return Reinsert(sentence, markers);

        if (ids.Count > MaxSentenceTokens)
            return TranslateLong(sentence, markers, tokenStarts, cancellationToken);

        ids.Add(_source.EndOfSentenceId);
        var result = Decode([.. ids], cancellationToken);
        var spans = new List<(int Start, int End)>();
        var text = _target.Decode(result.Target, spans);
        if (IsShortAnswer(sentence) && FirstSentenceEnd(text, spans) is { } kept)
        {
            // Very short inputs ("Oui.") tend to come back repeated ("Yes. Yes."): only the first sentence is kept.
            result = result with { Target = result.Target[..kept], Alignment = result.Alignment[..kept] };
            text = _target.Decode(result.Target, spans);
        }

        // A lone capitalized word ("Julien" in a signature) stays as written when the model finds copying it nearly as
        // likely as its own translation: names it would respell ("Julian"), not words like "Bonjour".
        if (IsSingleCapitalizedWord(sentence) && text != sentence)
        {
            var copy = _target.Encode(sentence).Select(static p => p.Id).ToArray();
            int[] vocabulary = [.. _shortlist.Generate([.. ids], _target.VocabularySize, _sharedVocabulary).Concat(copy).Concat(result.Target).Distinct().Order()];
            var copyScore = BeamSearch.Score(_model, [.. ids], copy, vocabulary, _target.EndOfSentenceId);
            var freeScore = BeamSearch.Score(_model, [.. ids], result.Target, vocabulary, _target.EndOfSentenceId);
            if (copyScore >= freeScore - NameMargin)
                return Reinsert(sentence, markers);
        }

        if (shouting)
            text = text.ToUpperInvariant();
        foreach (var p in ProtectedSpans.Restore(ref text, spans, [.. protectedSpans.Select(p => sentence[p.Start..p.End])]))
            all.Add(Literal(sentence, protectedSpans[p].Start, protectedSpans[p].End));

        all = [.. all.OrderBy(static m => m.Position)];
        if (all.Count == 0)
            return text;

        var sourceCuts = all.Select(m => CountBefore(tokenStarts, m.Position)).ToArray();
        var cuts = MarkerPlacement.MapCuts(sourceCuts, result.Alignment, MarkerPlacement.WordBoundaries(text, spans));
        return MarkerPlacement.Insert(text, spans, all, cuts);
    }

    /// <summary>
    /// Decodes with the lexical shortlist, then checks every decision against the whole vocabulary in one pass: when a
    /// word outside the shortlist scored higher (often the second piece of a rare word or name), it is added and the
    /// sentence decoded again. With greedy search the result is then the same as decoding over the whole vocabulary.
    /// </summary>
    private SentenceTranslation Decode(int[] ids, CancellationToken cancellationToken)
    {
        var vocabulary = _shortlist.Generate(ids, _target.VocabularySize, _sharedVocabulary);
        for (var attempt = 0; ; attempt++)
        {
            var result = BeamSearch.Translate(_model, ids, vocabulary, _target.EndOfSentenceId, _target.UnknownId, BeamSize, 2f, cancellationToken);
            if (vocabulary.Length == _allWords.Length)
                return result;

            var decisions = result.States.Length / _model.Dim;
            var chosen = new int[decisions];
            result.Target.CopyTo(chosen, 0);
            if (decisions > result.Target.Length)
                chosen[^1] = _target.EndOfSentenceId;
            var skip = new bool[_target.VocabularySize];
            foreach (var w in vocabulary)
                skip[w] = true;
            skip[_target.UnknownId] = true;
            var preferred = new int[decisions];
            _model.PreferredWords(result.States, chosen, skip, preferred);
            var missing = preferred.Where(static w => w >= 0).Distinct().ToArray();
            if (missing.Length == 0)
                return result;
            vocabulary = attempt < ShortlistRetries ? [.. vocabulary.Concat(missing).Order()] : _allWords;
        }
    }

    // Cuts an overlong sentence at punctuation near the middle (else between the words nearest the middle) and translates the halves.
    private string TranslateLong(string sentence, IReadOnlyList<Marker> markers, List<int> tokenStarts, CancellationToken cancellationToken)
    {
        var middle = tokenStarts[tokenStarts.Count / 2];
        var cut = -1;
        for (var distance = 0; distance < sentence.Length / 4 && cut < 0; distance++)
        {
            foreach (var at in (ReadOnlySpan<int>)[middle - distance, middle + distance])
            {
                if (at > 0 && at < sentence.Length - 1 && sentence[at] is ',' or ';' or ':' or '–' or '—' && char.IsWhiteSpace(sentence[at + 1]))
                {
                    cut = at + 1;
                    break;
                }
            }
        }

        for (var distance = 0; cut < 0 && distance < sentence.Length; distance++)
            foreach (var at in (ReadOnlySpan<int>)[middle - distance, middle + distance])
                if (at > 0 && at < sentence.Length && char.IsWhiteSpace(sentence[at - 1]) && !char.IsWhiteSpace(sentence[at]))
                {
                    cut = at;
                    break;
                }

        if (cut < 0)
            cut = middle;
        var left = markers.Where(m => m.Position < cut).ToList();
        var right = markers.Where(m => m.Position >= cut).Select(m => m with { Position = m.Position - cut }).ToList();
        var first = TranslateSentence(sentence[..cut], left, cancellationToken);
        var second = TranslateSentence(sentence[cut..], right, cancellationToken).TrimStart();

        // The halves are parts of one sentence: no full stop at the end of the first, no capital at the start of the second.
        first = first.TrimEnd();
        if (first.EndsWith('.') && !sentence[..cut].TrimEnd().EndsWith('.'))
            first = first[..^1];
        var head = sentence[cut..].TrimStart();
        if (head.Length > 0 && char.IsLower(head[0]) && second.Length > 1 && char.IsUpper(second[0]) && char.IsLower(second[1]))
            second = char.ToLowerInvariant(second[0]) + second[1..];
        return first.Length == 0 || second.Length == 0 ? first + second : first + " " + second;
    }

    // Nothing to translate (only emoji or symbols): the sentence stays as it is.
    private static string Reinsert(string sentence, IReadOnlyList<Marker> markers)
    {
        var builder = new System.Text.StringBuilder(sentence);
        for (var i = markers.Count - 1; i >= 0; i--)
            builder.Insert(markers[i].Position, markers[i].Value);
        return builder.ToString();
    }

    private static Marker Literal(string sentence, int start, int end) => new(start, sentence[start..end], MarkerKind.Literal,
        start > 0 && char.IsWhiteSpace(sentence[start - 1]), end < sentence.Length && char.IsWhiteSpace(sentence[end]));

    private static bool IsSingleCapitalizedWord(string sentence)
        => sentence.Length >= 2 && char.IsUpper(sentence[0]) && sentence.All(static c => char.IsLetter(c) || c == '-');

    private static bool HasWordsOutside(string sentence, List<(int Start, int End)> spans)
    {
        for (var i = 0; i < sentence.Length; i++)
            if (char.IsLetter(sentence[i]) && !spans.Exists(s => i >= s.Start && i < s.End))
                return true;
        return false;
    }

    // One or two words ending with the only sentence mark of the input ("Oui.", "D'accord !").
    private static bool IsShortAnswer(string sentence)
    {
        var body = sentence.AsSpan().TrimEnd().TrimEnd(".!?… ");
        return body.Length < sentence.TrimEnd().Length && body.IndexOfAny(".!?…") < 0 && WordCount(sentence) <= 2;
    }

    private static int WordCount(string text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
            if (char.IsLetterOrDigit(text[i]) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]) && text[i - 1] is not ('\'' or '’' or '-')))
                count++;
        return count;
    }

    // The number of target tokens up to the end of the first sentence, when more text follows it.
    private static int? FirstSentenceEnd(string text, List<(int Start, int End)> spans)
    {
        for (var k = 0; k < spans.Count - 1; k++)
        {
            var end = spans[k].End;
            if (end > 0 && text[end - 1] is '.' or '!' or '?' or '…' && spans[k + 1].Start > end && text.AsSpan(spans[k + 1].Start).Trim().Length > 0)
                return k + 1;
        }

        return null;
    }

    private static bool IsShouting(string sentence)
    {
        int upper = 0, lower = 0;
        foreach (var c in sentence)
        {
            if (char.IsUpper(c))
                upper++;
            else if (char.IsLower(c))
                lower++;
        }

        return upper >= 6 && upper >= 4 * lower;
    }

    private static string SentenceCase(string sentence) => string.Create(sentence.Length, sentence, static (span, s) =>
    {
        var start = true;
        for (var i = 0; i < s.Length; i++)
        {
            span[i] = start ? s[i] : char.ToLowerInvariant(s[i]);
            if (char.IsLetter(s[i]))
                start = false;
            else if (s[i] is '.' or '!' or '?')
                start = true;
        }
    });

    private static int CountBefore(List<int> tokenStarts, int position)
    {
        var count = 0;
        while (count < tokenStarts.Count && tokenStarts[count] < position)
            count++;
        return count;
    }

    public void Dispose() => _model.Dispose();
}

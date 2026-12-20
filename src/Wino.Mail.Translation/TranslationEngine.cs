using System.Text;
using Wino.Mail.Translation.Kernels;
using Wino.Mail.Translation.Text;

namespace Wino.Mail.Translation;

/// <summary>The texts in the order given, and how many stayed unchanged because no installed model reads their language.</summary>
public sealed record TranslationOutput(IReadOnlyList<string> Texts, int UntranslatedTexts);

public sealed record TranslationEngineOptions
{
    /// <summary>Folder with one sub-folder per direction, named "{from}-{to}" (for example "fr-en").</summary>
    public required string ModelsDirectory { get; init; }

    public int Threads { get; init; } = 4;

    public int BeamSize { get; init; } = 1;

    /// <summary>Models nobody used for this long are unloaded and their memory freed.</summary>
    public TimeSpan IdleUnload { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>At most this many directions stay loaded (a pivot needs two).</summary>
    public int MaxLoadedModels { get; init; } = 2;

    public KernelLevel? Level { get; init; }
}

/// <summary>
/// Local translation with Firefox Translations models. Texts may contain protected markers (⟦i1⟧…⟦/i1⟧, ⟦p1⟧) that come
/// back complete. Without a direct model the translation goes through English. Thread-safe.
/// </summary>
public sealed class TranslationEngine : IDisposable
{
    private const string Pivot = "en";

    // A text is taken to be in another language than the mail's only when the detector is clear about it on enough
    // words: on a short line ("Voici son message :", a table cell) function words point anywhere, and translating such
    // a line from a wrong language, or leaving it untranslated, is worse than translating it from the mail's language.
    private const float OtherLanguageConfidence = 0.3f;
    private const int OtherLanguageMinimumWords = 8;

    private readonly TranslationEngineOptions _options;
    private readonly Dictionary<(string From, string To), Entry> _loaded = [];
    private readonly Lock _lock = new();
    private readonly Timer _timer;
    private bool _disposed;

    public TranslationEngine(TranslationEngineOptions options)
    {
        _options = options;
        var period = options.IdleUnload > TimeSpan.Zero ? options.IdleUnload / 2 : Timeout.InfiniteTimeSpan;
        _timer = new Timer(_ => UnloadIdle(), null, period, period);
    }

    public LanguageDetector Detector { get; } = new();

    /// <summary>Directions installed in <see cref="TranslationEngineOptions.ModelsDirectory"/>.</summary>
    public IReadOnlyList<(string From, string To)> InstalledPairs()
    {
        if (!Directory.Exists(_options.ModelsDirectory))
            return [];
        var pairs = new List<(string, string)>();
        foreach (var directory in Directory.EnumerateDirectories(_options.ModelsDirectory))
        {
            var parts = Path.GetFileName(directory).Split('-');
            if (parts.Length == 2)
                pairs.Add((parts[0], parts[1]));
        }

        return pairs;
    }

    /// <summary>The directions used to go from <paramref name="from"/> to <paramref name="to"/>, or null when impossible.</summary>
    public IReadOnlyList<(string From, string To)>? Route(string from, string to)
    {
        if (from == to)
            return [];
        var pairs = InstalledPairs();
        if (pairs.Contains((from, to)))
            return [(from, to)];
        if (from != Pivot && to != Pivot && pairs.Contains((from, Pivot)) && pairs.Contains((Pivot, to)))
            return [(from, Pivot), (Pivot, to)];
        return null;
    }

    /// <summary>
    /// Translates each text to <paramref name="to"/>. With no <paramref name="from"/>, the language is detected from all
    /// texts together. A text clearly written in another language (a quoted reply, a pasted paragraph) is translated
    /// from that language when a model allows it, and otherwise, like a text already in the target language, returned
    /// unchanged.
    /// </summary>
    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string? from, string to, CancellationToken cancellationToken = default)
        => (await TranslateAsync(texts, from, to, detectEachText: true, cancellationToken).ConfigureAwait(false)).Texts;

    /// <summary>
    /// Like <see cref="TranslateAsync(IReadOnlyList{string}, string?, string, CancellationToken)"/>. With
    /// <paramref name="detectEachText"/> false every text is translated from <paramref name="from"/> (the user named the
    /// language). The result counts the texts left unchanged because they are clearly in a language that no installed
    /// model translates to <paramref name="to"/>.
    /// </summary>
    public async Task<TranslationOutput> TranslateAsync(IReadOnlyList<string> texts, string? from, string to, bool detectEachText, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var clean = texts.Select(static t => MarkedText.Parse(t).Clean).ToArray();
        from ??= Detector.Detect(string.Join('\n', clean))?.Language
            ?? throw new InvalidOperationException("The source language could not be detected.");
        if (from != to && Route(from, to) is null)
            throw new NotSupportedException($"No model translates {from} to {to}.");

        var results = texts.ToArray();
        var untranslated = 0;
        var groups = Enumerable.Range(0, texts.Count).GroupBy(i => detectEachText ? SourceOf(clean[i], from) : from).Where(g => g.Key != to);
        foreach (var group in groups)
        {
            if (Route(group.Key, to) is not { } route)
            {
                untranslated += group.Count();
                continue;
            }

            IReadOnlyList<string> current = [.. group.Select(i => texts[i])];
            foreach (var (hopFrom, hopTo) in route)
            {
                var entry = Acquire(hopFrom, hopTo);
                try
                {
                    current = await TranslateWithAsync(entry.Model, current, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    Release(entry);
                }
            }

            foreach (var (i, k) in group.Select(static (i, k) => (i, k)))
                results[i] = current[k];
        }

        return new TranslationOutput(results, untranslated);
    }

    // The language of one text: the expected one unless the detector is sure of another on enough words.
    private string SourceOf(string text, string expected)
        => CountWords(text) >= OtherLanguageMinimumWords && Detector.Detect(text) is { Confidence: >= OtherLanguageConfidence } d && d.Language != expected
            ? d.Language
            : expected;

    private static int CountWords(string text)
    {
        var count = 0;
        var inWord = false;
        foreach (var c in text)
        {
            var letter = char.IsLetterOrDigit(c);
            if (letter && !inWord)
                count++;
            inWord = letter;
        }

        return count;
    }

    /// <summary>Frees every loaded model that is not in use.</summary>
    public void UnloadAll() => Unload(TimeSpan.Zero);

    public long LoadedBytes
    {
        get
        {
            lock (_lock)
                return _loaded.Values.Sum(static e => e.Model.SizeInBytes);
        }
    }

    private async Task<IReadOnlyList<string>> TranslateWithAsync(TranslationModel model, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var documents = texts.Select(static t => MarkedText.Parse(t)).ToArray();
        var sentences = new List<(int Document, int Start, int End)>();
        for (var d = 0; d < documents.Length; d++)
        {
            var document = documents[d];
            var breaks = new HashSet<int>();
            for (var i = 0; i < document.Markers.Count; i++)
                if (document.IsBreak(i))
                    breaks.Add(document.Markers[i].Position);
            foreach (var (start, end) in SentenceSplitter.Split(document.Clean, breaks, model.From))
                sentences.Add((d, start, end));
        }

        var translated = new string[sentences.Count];
        var order = Enumerable.Range(0, sentences.Count).OrderByDescending(i => sentences[i].End - sentences[i].Start);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.Threads), CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(order, parallel, (i, token) =>
        {
            var (d, start, end) = sentences[i];
            var inside = documents[d].Markers
                .Where(m => m.Position > start && m.Position < end)
                .Select(m => m with { Position = m.Position - start })
                .ToList();
            translated[i] = model.TranslateSentence(documents[d].Clean[start..end], inside, token);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var results = new string[documents.Length];
        var next = 0;
        for (var d = 0; d < documents.Length; d++)
        {
            var document = documents[d];
            var builder = new StringBuilder(document.Clean.Length * 5 / 4);
            var position = 0;
            var marker = 0;
            for (; next < sentences.Count && sentences[next].Document == d; next++)
            {
                var (_, start, end) = sentences[next];
                AppendGap(builder, document, position, start, ref marker);
                builder.Append(translated[next]);
                while (marker < document.Markers.Count && document.Markers[marker].Position < end)
                    marker++;
                position = end;
            }

            AppendGap(builder, document, position, document.Clean.Length, ref marker);
            results[d] = builder.ToString();
        }

        return results;
    }

    // Text between sentences is kept, with the markers that sit in it (including those at a sentence edge).
    private static void AppendGap(StringBuilder builder, MarkedText document, int from, int to, ref int marker)
    {
        var position = from;
        while (marker < document.Markers.Count && document.Markers[marker].Position <= to)
        {
            var m = document.Markers[marker];
            builder.Append(document.Clean, position, m.Position - position);
            builder.Append(m.Value);
            position = m.Position;
            marker++;
        }

        builder.Append(document.Clean, position, to - position);
    }

    private Entry Acquire(string from, string to)
    {
        lock (_lock)
        {
            if (!_loaded.TryGetValue((from, to), out var entry))
            {
                var model = new TranslationModel(Path.Combine(_options.ModelsDirectory, $"{from}-{to}"), from, to) { BeamSize = _options.BeamSize };
                if (_options.Level is { } level)
                    model.Level = level;
                entry = new Entry(model);
                _loaded[(from, to)] = entry;
            }

            entry.Users++;
            entry.LastUsed = Environment.TickCount64;
            TrimToLimit();
            return entry;
        }
    }

    private void Release(Entry entry)
    {
        lock (_lock)
        {
            entry.Users--;
            entry.LastUsed = Environment.TickCount64;
            TrimToLimit();
        }
    }

    private void TrimToLimit()
    {
        while (_loaded.Count > _options.MaxLoadedModels)
        {
            var idle = _loaded.Where(static p => p.Value.Users == 0).OrderBy(static p => p.Value.LastUsed).FirstOrDefault();
            if (idle.Value is null)
                return;
            _loaded.Remove(idle.Key);
            idle.Value.Model.Dispose();
        }
    }

    private void UnloadIdle() => Unload(_options.IdleUnload);

    private void Unload(TimeSpan idleFor)
    {
        lock (_lock)
        {
            var now = Environment.TickCount64;
            foreach (var (key, entry) in _loaded.ToArray())
            {
                if (entry.Users == 0 && now - entry.LastUsed >= idleFor.TotalMilliseconds)
                {
                    _loaded.Remove(key);
                    entry.Model.Dispose();
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Dispose();
        UnloadAll();
    }

    private sealed class Entry(TranslationModel model)
    {
        public TranslationModel Model { get; } = model;

        public int Users { get; set; }

        public long LastUsed { get; set; }
    }
}

#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace Wino.Core.Domain.Models.LocalAi;

/// <summary>
/// One translation direction, with two-letter ISO 639-1 codes in lower case ("fr", "en"). A model translates one
/// direction only: fr → en and en → fr are two models.
/// </summary>
public readonly record struct LocalTranslationPair(string From, string To)
{
    public override string ToString() => $"{From}-{To}";
}

/// <summary>A model installed on this device.</summary>
/// <param name="Version">The catalogue version of the model, for example "1.0".</param>
/// <param name="SizeInBytes">The size of its files on disk.</param>
public sealed record LocalTranslationModelInfo(LocalTranslationPair Pair, string Version, long SizeInBytes);

/// <summary>A model that must be downloaded before a direction can be used.</summary>
/// <param name="SizeInBytes">The total size of its files, as the catalogue gives it.</param>
public sealed record LocalTranslationModelDownload(LocalTranslationPair Pair, string Version, long SizeInBytes);

/// <summary>
/// What translating <see cref="SourceLanguage"/> into <see cref="TargetLanguage"/> needs on this device: the models used
/// in order (one, or two through English) and those still to download.
/// </summary>
/// <param name="IsOffered">False when the catalogue has no way to translate these languages; then the lists are empty.</param>
/// <param name="Route">The directions used, in order. Empty when the two languages are the same or the pair is not offered.</param>
/// <param name="Missing">The models of <paramref name="Route"/> that are not installed yet, with their download size.</param>
public sealed record LocalTranslationRequirement(
    string SourceLanguage,
    string TargetLanguage,
    bool IsOffered,
    IReadOnlyList<LocalTranslationPair> Route,
    IReadOnlyList<LocalTranslationModelDownload> Missing)
{
    /// <summary>True when the pair goes through English (two models).</summary>
    public bool IsThroughEnglish => Route.Count > 1;

    /// <summary>True when the pair is offered and every model it needs is installed.</summary>
    public bool IsReady => IsOffered && Missing.Count == 0;

    /// <summary>The bytes to download before the pair can be used: the sum of <see cref="Missing"/>.</summary>
    public long DownloadSizeInBytes => Missing.Sum(static m => m.SizeInBytes);

    public static LocalTranslationRequirement NotOffered(string sourceLanguage, string targetLanguage)
        => new(sourceLanguage, targetLanguage, false, [], []);
}

/// <summary>Progress of an install, over all the models it downloads.</summary>
/// <param name="Pair">The model being downloaded now.</param>
/// <param name="ModelIndex">Its position, from 1 to <paramref name="ModelCount"/>.</param>
/// <param name="BytesDone">Bytes received so far, all models together.</param>
/// <param name="BytesTotal">Bytes to receive, all models together (<see cref="LocalTranslationRequirement.DownloadSizeInBytes"/>).</param>
public sealed record LocalTranslationInstallProgress(
    LocalTranslationPair Pair,
    int ModelIndex,
    int ModelCount,
    long BytesDone,
    long BytesTotal)
{
    /// <summary>From 0 to 1.</summary>
    public double Fraction => BytesTotal <= 0 ? 0 : System.Math.Clamp((double)BytesDone / BytesTotal, 0, 1);
}

/// <summary>The result of a translation on this device.</summary>
/// <param name="Texts">One text per input text, in the same order, protected markers (⟦i1⟧…⟦/i1⟧, ⟦p1⟧) kept.</param>
/// <param name="SourceLanguage">The language translated from: the one given, or the one detected.</param>
/// <param name="ModelKey">
/// Names the engine and the version of every model used, for example "firefox:fr-en@1.0" or
/// "firefox:fr-en@1.0+en-de@2.1". Part of the cache key, so a new model writes a new entry.
/// </param>
/// <param name="UntranslatedTexts">
/// Texts returned as they were although they are in another language than the target, because no installed model
/// covers their language. A result with a value above zero is incomplete and is not cached.
/// </param>
public sealed record LocalTranslationResult(
    IReadOnlyList<string> Texts,
    string SourceLanguage,
    string ModelKey,
    int UntranslatedTexts = 0);

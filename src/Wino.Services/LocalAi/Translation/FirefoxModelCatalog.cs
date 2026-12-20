#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Services.LocalAi.Translation;

/// <summary>One file of a Firefox Translations model, as Mozilla's record list gives it.</summary>
/// <param name="Name">The file name in the model folder, for example "model.fren.intgemm.alphas.bin".</param>
/// <param name="Size">Its exact size in bytes.</param>
/// <param name="Sha256">Its SHA-256, 64 lower-case hexadecimal characters.</param>
/// <param name="Location">Its path on <see cref="FirefoxModelCatalog.AttachmentHost"/>.</param>
internal sealed record FirefoxModelFile(string Name, long Size, string Sha256, string Location);

/// <summary>One direction of the catalogue: the release version this app downloads and its files.</summary>
internal sealed record FirefoxModel(string From, string To, string Version, IReadOnlyList<FirefoxModelFile> Files)
{
    public LocalTranslationPair Pair => new(From, To);

    public long Size => Files.Sum(static f => f.Size);
}

/// <summary>
/// The Firefox Translations models this app may download, embedded at build time (<c>FirefoxModelCatalog.Data.cs</c>,
/// generated from Mozilla's record list). Every entry is checked again here even though it is embedded: a name that
/// could leave the model folder, a location outside Mozilla's model path, a size out of bounds or a malformed hash
/// removes the whole direction.
/// </summary>
internal static partial class FirefoxModelCatalog
{
    /// <summary>The only host files are downloaded from (HTTPS).</summary>
    public const string AttachmentHost = "firefox-settings-attachments.cdn.mozilla.net";

    /// <summary>Upper bound for one file, whatever the catalogue says.</summary>
    public const long MaximumFileSize = 256L * 1024 * 1024;

    public const string Pivot = "en";

    private static readonly FrozenDictionary<LocalTranslationPair, FirefoxModel> s_models =
        CreateModels().Where(static m => IsValid(m, requireLocation: true)).ToFrozenDictionary(static m => m.Pair);

    public static IReadOnlyCollection<FirefoxModel> Models => s_models.Values;

    public static FirefoxModel? Find(LocalTranslationPair pair) => s_models.GetValueOrDefault(pair);

    /// <summary>
    /// The directions that translate <paramref name="from"/> into <paramref name="to"/>: the direct model, or two through
    /// English. Empty when the languages are the same; null when the catalogue has no way.
    /// </summary>
    public static IReadOnlyList<LocalTranslationPair>? Route(string from, string to)
    {
        if (from == to)
            return [];
        var direct = new LocalTranslationPair(from, to);
        if (s_models.ContainsKey(direct))
            return [direct];
        if (from == Pivot || to == Pivot)
            return null;
        LocalTranslationPair first = new(from, Pivot), second = new(Pivot, to);
        return s_models.ContainsKey(first) && s_models.ContainsKey(second) ? [first, second] : null;
    }

    public static Uri GetUri(FirefoxModelFile file) => new($"https://{AttachmentHost}/{file.Location}", UriKind.Absolute);

    /// <summary>The checks for an installed model's manifest, which keeps no download location.</summary>
    public static bool IsValidInstalled(FirefoxModel model) => IsValid(model, requireLocation: false);

    private static bool IsValid(FirefoxModel model, bool requireLocation)
    {
        if (!IsLanguage(model.From) || !IsLanguage(model.To) || model.From == model.To || !VersionPattern().IsMatch(model.Version) || model.Files.Count is < 3 or > 4)
            return false;

        var pair = model.From + model.To;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in model.Files)
        {
            if (!names.Add(file.Name) || !IsExpectedName(file.Name, pair) || file.Size <= 0 || file.Size > MaximumFileSize ||
                !HashPattern().IsMatch(file.Sha256) || (requireLocation ? !LocationPattern().IsMatch(file.Location) : file.Location.Length != 0))
                return false;
        }

        return names.Contains($"model.{pair}.intgemm.alphas.bin") && names.Contains($"lex.50.50.{pair}.s2t.bin") &&
               (names.Contains($"vocab.{pair}.spm") || names.Contains($"srcvocab.{pair}.spm") && names.Contains($"trgvocab.{pair}.spm"));
    }

    /// <summary>Only the file names the engine reads: nothing else can be written into a model folder.</summary>
    private static bool IsExpectedName(string name, string pair)
        => name == $"model.{pair}.intgemm.alphas.bin" || name == $"lex.50.50.{pair}.s2t.bin" ||
           name == $"vocab.{pair}.spm" || name == $"srcvocab.{pair}.spm" || name == $"trgvocab.{pair}.spm";

    public static bool IsLanguage(string code) => code.Length == 2 && code[0] is >= 'a' and <= 'z' && code[1] is >= 'a' and <= 'z';

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex HashPattern();

    [GeneratedRegex(@"^main-workspace/translations-models/[A-Za-z0-9-]{1,120}\.(bin|spm)$", RegexOptions.CultureInvariant)]
    private static partial Regex LocationPattern();
}

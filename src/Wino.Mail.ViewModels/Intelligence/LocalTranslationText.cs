#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Wino.Core.Domain;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Mail.ViewModels.Intelligence;

/// <summary>The texts the reader and the settings show about on-device translation: language names and sizes.</summary>
internal static class LocalTranslationText
{
    private const double BytesPerMegabyte = 1024d * 1024d;

    /// <summary>Whole megabytes; anything above zero shows as at least 1.</summary>
    public static string Megabytes(long bytes)
    {
        if (bytes <= 0)
            return 0.ToString(CultureInfo.CurrentCulture);

        return Math.Max(1d, Math.Round(bytes / BytesPerMegabyte)).ToString("0", CultureInfo.CurrentCulture);
    }

    /// <summary>The name of a language: the app's own label when it has one, else the system's name, else the code.</summary>
    /// <remarks>Same order as the coordinator's messages, so the consent and the errors name a language the same way.</remarks>
    public static string LanguageName(string code)
    {
        var language = Normalize(code) ?? code;
        var option = AiActionCatalog.GetTranslateLanguageOptions().FirstOrDefault(o => Normalize(o.Code) == language);
        if (option is not null)
            return option.Label;

        try
        {
            var culture = CultureInfo.GetCultureInfo(language, predefinedOnly: true);
            if (!string.IsNullOrWhiteSpace(culture.DisplayName) && culture.Name.Length > 0)
                return culture.DisplayName;
        }
        catch (CultureNotFoundException)
        {
        }

        return language;
    }

    public static string PairName(LocalTranslationPair pair)
        => string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_PairFormat, LanguageName(pair.From), LanguageName(pair.To));

    public static string Consent(LocalTranslationRequirement requirement)
        => string.Format(
            CultureInfo.CurrentCulture,
            // "Two sets of files" only when both models of a route through English are missing.
            requirement.Missing.Count > 1 ? Translator.LocalTranslation_ConsentThroughEnglishFormat : Translator.LocalTranslation_ConsentFormat,
            LanguageName(requirement.SourceLanguage),
            LanguageName(requirement.TargetLanguage),
            Megabytes(requirement.DownloadSizeInBytes));

    public static string Downloading(long bytesDone, long bytesTotal)
        => string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_DownloadingFormat, Megabytes(bytesDone), Megabytes(bytesTotal));

    private static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var value = code.Trim().Replace('_', '-').ToLowerInvariant();
        if (value is "zh-tw" or "zh-hk" or "zh-mo" || value.StartsWith("zh-hant", StringComparison.Ordinal))
            return "zh-hant";

        var dash = value.IndexOf('-');
        return dash > 0 ? value[..dash] : value;
    }
}

#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Services.LocalAi.Translation;

/// <summary>Language codes as the on-device engine uses them, and their names for messages.</summary>
internal static class LocalTranslationLanguages
{
    /// <summary>
    /// The two-letter code of <paramref name="code"/> in lower case ("fr-FR" → "fr"). Traditional Chinese keeps a longer
    /// code ("zh-hant"), since the catalogue offers Simplified Chinese only under "zh". Null for an empty code.
    /// </summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var value = code.Trim().Replace('_', '-').ToLowerInvariant();
        if (value is "zh-tw" or "zh-hk" or "zh-mo" || value.StartsWith("zh-hant", StringComparison.Ordinal))
            return "zh-hant";

        var dash = value.IndexOf('-');
        return dash > 0 ? value[..dash] : value;
    }

    /// <summary>The name of a language for the user: the app's own label when it has one, else the system's name, else the code.</summary>
    public static string DisplayName(string code)
    {
        var language = Normalize(code) ?? code;
        var option = AiActionCatalog.GetTranslateLanguageOptions().FirstOrDefault(o => Normalize(o.Code) == language);
        if (option is not null)
            return option.Label;

        try
        {
            var culture = CultureInfo.GetCultureInfo(language, predefinedOnly: true);
            if (!string.IsNullOrWhiteSpace(culture.DisplayName) && !string.Equals(culture.Name, string.Empty, StringComparison.Ordinal))
                return culture.DisplayName;
        }
        catch (CultureNotFoundException)
        {
        }

        return language;
    }
}

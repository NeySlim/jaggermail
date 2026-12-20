using Wino.Core.Domain.Enums;
using Wino.Core.SourceGeneration.Translator;

namespace Wino.Core.Domain;

/// <summary>
/// Translator class for translation.
/// All translations generated automatically by the source generator.
/// </summary>
[TranslatorGen]
public partial class Translator
{
    public static string GetTranslatedString(string key) => Resources.GetTranslatedString(key);

    /// <summary>
    /// Whether a sentence about <paramref name="count"/> things takes its singular form in the loaded language: 1, and
    /// in French also 0 (« 0 message envoyé »). Only English and French have the singular sentences; another language
    /// keeps its own plural one, which beats an English sentence in its screens.
    /// </summary>
    public static bool IsSingular(long count) => Resources.Language switch
    {
        AppLanguage.French => count is 0 or 1,
        AppLanguage.English or AppLanguage.None => count == 1,
        _ => false,
    };
}

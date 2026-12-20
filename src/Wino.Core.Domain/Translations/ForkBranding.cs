#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Translations;

/// <summary>
/// The names of this fork, applied to the strings when a language loads so that the upstream translation files stay
/// untouched. What Wino still runs itself (Wino Account, Plus, Pro, its servers, website and Store listing) keeps its
/// name. Intelligence and Assistant run on the user's own AI providers, so they carry the fork's name. The packaged
/// names are in branding/jaggermail/release-profile.json.
/// </summary>
public static partial class ForkBranding
{
    public const string Mail = "Jaggermail";
    public const string Calendar = "Jagger Calendrier";
    public const string Contacts = "Jagger Contacts";
    public const string Tasks = "Jagger Tâches";
    public const string Settings = "Jagger Paramètres";
    public const string Intelligence = "Jagger Intelligence";
    public const string Assistant = "Jagger Assistant";

    /// <summary>The Linux application id, also the name of its desktop entry and icon.</summary>
    public const string LinuxApplicationId = "app.jaggermail.Mail";

    /// <summary>The Linux executable and its XDG folders.</summary>
    public const string LinuxCommand = "jaggermail";

    // Words before or after the name that mean Wino's own services rather than this app.
    private const string ServiceBefore =
        "comptes?|serveurs?|services?|session|support|extensions|add-on|complémentaire|pack IA|API|facturation|e-mails|" +
        "développeurs|communauté|site web|évaluer|rate";

    private const string ServiceAfter =
        "accounts?|plus|pro|AI|IA|API|servers?|services?|session|add-ons?|billing|email delivery|" +
        "developers|community|website";

    // Some languages attach an ending to "Mail", so nothing is required after it. The atomic group keeps "Wino Mail
    // website" whole instead of retrying it as a bare "Wino".
    [GeneratedRegex(@"(?<!\b(?i:" + ServiceBefore + @")(?: de)?[ \u00A0])(?<![A-Za-z0-9_])Wino(?> (Mail|Calendar|People|Contacts|To Do)|\b)(?![-\u2011]|(?:['\u2019]s)?[ \u00A0](?i:" + ServiceAfter + @")\b)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ProductName();

    // "Wino Intelligence", "Wino Assistant", and the French "l'Assistant Wino" and "d'Intelligence de Wino".
    [GeneratedRegex(@"\bWino[ \u00A0](?<intelligence>(?i:intelligence))\b|\bWino[ \u00A0](?i:assistant)\b|(?:\b[lL]['\u2019])?\b(?i:assistant)[ \u00A0]Wino\b|\b(?<of>[dD])['\u2019](?<intelligence>Intelligence)[ \u00A0]de[ \u00A0]Wino\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex ServiceName();

    public static void Apply(Dictionary<string, string> strings, AppLanguage language)
    {
        // The wording around a bare "Wino" was only checked in these two languages.
        var replacesBareName = language is AppLanguage.English or AppLanguage.French;

        foreach (var (key, value) in strings.ToArray())
        {
            if (value is null || !value.Contains("Wino"))
                continue;

            var renamed = ServiceName().Replace(value, match =>
                match.Groups["of"] is { Success: true } of ? (of.Value == "D" ? "De " : "de ") + Intelligence
                : match.Groups["intelligence"].Success ? Intelligence
                : Assistant);

            strings[key] = ProductName().Replace(renamed, match => match.Groups[1].Value switch
            {
                "Mail" => Mail,
                "Calendar" => Calendar,
                "People" or "Contacts" => Contacts,
                "To Do" => Tasks,
                _ => replacesBareName ? Mail : match.Value
            });
        }
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Wino.Services.LocalAi.KeySentences;

/// <summary>Every weight, limit and word list of the key sentence rules. Words match whole, ignoring case.</summary>
internal static class Rules
{
    // Scores added to a sentence.
    public const double Ask = 3;            // something is asked of the reader
    public const double SoftAsk = 1;        // "vous pouvez", "let us know": an option rather than a request
    public const double Question = 1.5;     // ends with a question mark
    public const double News = 2;           // a decision or a change: cancelled, moved, confirmed, will take place
    public const double Deadline = 1.5;     // "avant le", "by", "bis", with a date or time in the sentence
    public const double DateOrTime = 2;
    public const double Appointment = 1;    // both a day and a time of day: a meeting point
    public const double Amount = 2;
    public const double Place = 1;
    public const double Code = 1.5;
    public const double FactLine = 1.5;     // a short "Label: value" line holding a date, amount or code
    public const double Lead = 1;           // first sentence of the content
    public const double Courtesy = -3;      // thanks, hopes, apologies, "do not hesitate"
    public const double Filler = -2;        // "if you already paid, ignore this", "for any question"
    public const double Fragment = -1.5;    // fewer than four words and no fact in it
    public const double Long = -1;          // longer than LongSentence characters
    public const double Reversal = 3;       // a negated decision qualifies the news around it: "ne sont pas annulés", "not cancelled"

    // Choice.
    public const double MinScore = 3;       // a sentence below this is never shown
    public const double MinShare = 0.45;    // nor one below this share of the best sentence
    public const int MaxSentences = 3;
    public const int MaxChars = 300;
    public const int LongSentence = 220;
    public const double NearDuplicate = 0.5; // word overlap (Jaccard) above which a sentence repeats a chosen one
    public const int ShortMailSentences = 2; // a mail with this many sentences or fewer gets no summary
    public const int ShortMailChars = 300;  // nor one with at most two substantive sentences whose whole text fits in this
    public const int MaxInputChars = 32_000; // only the start of a longer body is read: the key sentences of a mail come early

    public static readonly Regex ReversalCue = new(
        @"(?<!\p{L})(pas|plus|not|no longer|never|nicht|kein\p{L}*|no|non|niet|não|не)\s+(\p{L}+\s+)?(annul\p{L}*|report\p{L}*|supprim\p{L}*|cancel\p{L}*|postpon\p{L}*|" +
        @"abgesagt|verschoben|cancelad\p{L}*|annullat\p{L}*|geannuleerd|отмен\p{L}*)(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A rule stated as a need: "every merge request needs two approvals", not "your needs".</summary>
    public static readonly Regex Requirement = new(
        @"(?<!(your|our|their|my|his|her|special|specific|business|customer)\s)(?<![\p{L}\p{N}])needs(?!\s+(of|and|are|is)(?!\p{L}))(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static readonly Regex AskCue = Words(
        "merci de", "merci d'", "pouvez-vous", "pourriez-vous", "peux-tu", "pourrais-tu", "tu peux", "est-ce que tu peux",
        "est-ce que vous pouvez", "veuillez", "pensez à", "n'oubliez pas", "il faut", "il faudrait", "vous devez", "devez",
        "doit", "doivent", "devra", "devront", "présentez-vous", "je vous propose", "je te propose", "on peut", "préviens-moi",
        "prévenez-moi", "n'oublie pas", "oublie pas", "rappelle-moi", "appelle-moi", "dis-moi", "dites-moi", "me dire", "envoie-moi", "envoyez-moi", "changez-le", "à retourner", "à rendre",
        "please", "could you", "can you", "would you", "kindly", "make sure", "be sure to", "remember to", "don't forget",
        "must", "need to", "needs to", "we need", "i need", "j'ai besoin", "nous avons besoin", "on a besoin", "have to", "has to", "is required", "are required",
        "bitte", "können sie", "könnten sie", "müssen", "sollten sie",
        "por favor", "le rogamos", "rogamos", "debe", "deberá", "realice", "envíe",
        "per favore", "si prega", "è pregato", "sono pregati", "deve", "dovete", "dovrà",
        "lütfen", "gerekmektedir", "gerekiyor", "rica ederiz", "requires", "require", "mandatory", "obligatoire", "obligatoires",
        "gelieve", "graag", "moet", "moeten", "favor", "precisa", "deverá", "devem",
        "просим", "просьба", "пожалуйста", "необходимо", "нужно", "прошу");

    /// <summary>
    /// An imperative opening the sentence or following a short condition: "Pensez à", "N'envoyez pas", "Si ce n'est pas
    /// vous, changez…", "Back up…", "Also, swap…". French by its "-ez" ending or a few "tu" verbs, English by a list of verbs.
    /// </summary>
    public static readonly Regex ImperativeStart = new(
        @"^((p\.?-?\s?s|n\.?\s?b)\.?\s*:?\s*)?((si|if|sinon|otherwise|en cas d\p{L}*|in case|then|also|and|puis|ensuite|et|so|alors|aussi|d'ici là|meanwhile|in the meantime)(?!\p{L})[^,;:.?!]{0,80}[,;:]\s*)?" +
        @"((surtout\s+)?(n'|ne\s+)?(?!chez|assez|rez)\p{L}{2,}ez(-(le|la|les|nous|vous|moi|y|en))?" +
        @"|(pense|ramène|apporte|envoie|préviens|rappelle|appelle|vérifie|réserve)|(please\s+)?(back up|bring|send|sign|return|reply|respond|call|check|update|review|confirm|complete|submit|fill in|fill out|pay|book|" +
        @"register|join|remember|keep|save|change|reset|contact|read|swap|install|restart|log in|log out|sign in|sign up|make sure|take|stop|avoid|use|" +
        @"prepare|plan|forward|upload|download|print|approve|cancel|renew|move|switch|enable|disable|turn off|turn on|lock|clear|remove|delete|add))(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A question that asks someone to do something: "Could each lead bring…?", "Kunt u … bevestigen?".</summary>
    public static readonly Regex AskQuestion = new(
        @"^(could|can|would|will|pourriez|pourrais|peux|pouvez|est-ce que (tu|vous) (peux|pouvez|pourrais|pourriez)|kunt|kun|wilt|können|könnten|" +
        @"podría|podrías|puede|pueden|potrebbe|potresti|può|pode|poderia|можете|могли)(?!\p{L})(?!\s+(i|we|je|nous)(?!\p{L})).*\?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static readonly Regex SoftAskCue = Words(
        "vous pouvez", "il vous reste", "let us know", "let me know", "you can", "sie können", "puede", "può", "можете",
        "vous propose", "vous proposons", "te propose", "is waiting for you", "vous attend", "vous attendent", "u kunt", "você pode");

    /// <summary>A courtesy condition that turns a request into an option: "va le voir si tu peux".</summary>
    public static readonly Regex OptionalCondition = Words(
        "si tu peux", "si vous pouvez", "si tu veux", "si vous voulez", "si ça te dit", "if you can", "if you want", "if you like", "if you feel like");

    public static readonly Regex NewsCue = Words(
        "vous informer", "vous informons", "au regret", "avons le plaisir", "est disponible", "sont disponibles", "expire", "expirera",
        "inform you", "regret to inform", "pleased to", "is available", "are available", "expires", "will expire",
        "teilen ihnen mit", "informamos", "le informamos", "informiamo", "è disponibile", "сообщаем", "уведомляем", "bilgilendiririz",
        "annulé", "annulée", "annulés", "annulées", "reporté", "reportée", "reportés", "repoussé", "repoussée", "déplacé",
        "déplacée", "décalé", "décalée", "confirmé", "confirmée", "validé", "validée", "accepté", "acceptée", "refusé",
        "refusée", "retenu", "retenue", "expédié", "expédiée", "livré", "livrée", "fixé", "fixée", "aura lieu", "auront lieu",
        "sera", "seront", "passera", "décision", "décidé", "remplacé", "coupé", "fermé", "fermée", "indisponible",
        "indisponibles", "hospitalisé", "hospitalisée", "opéré", "opérée", "a été", "ont été", "est maintenu", "sont maintenus",
        "has been", "have been", "will be", "is moved", "moved", "rescheduled", "cancelled", "canceled", "postponed",
        "approved", "accepted", "rejected", "signed off", "decided", "shipped", "closed", "unavailable", "is now", "set for",
        "will increase", "remains unpaid", "delighted to offer", "new sign-in", "move to", "moves to", "take effect", "takes effect",
        "will take effect", "prend effet", "prendra effet", "entre en vigueur", "entrera en vigueur", "augmente", "augmentera", "passe de", "passe à",
        "verplaatst", "geannuleerd", "bevestigd", "acté", "actée", "entériné", "entérinée", "agreed", "settled", "adiada", "adiado", "cancelada", "cancelado", "confirmada",
        "verschoben", "abgesagt", "bestätigt", "findet", "wird", "werden",
        "aplazado", "aplazada", "cancelado", "cancelada", "confirmado", "vence", "será",
        "fissata", "fissato", "rinviata", "rinviato", "annullata", "annullato", "sarà",
        "edilecektir", "edilecek", "ertelendi", "iptal", "verildi",
        "переносится", "перенесено", "отменяется", "отменено", "состоится", "будет");

    public static readonly Regex DeadlineCue = Words(
        "avant", "d'ici", "au plus tard", "jusqu'au", "jusqu'à", "dès", "à compter du", "à partir du", "à partir de",
        "by", "before", "until", "no later than", "within", "starting",
        "bis", "spätestens", "ab", "antes de", "hasta", "entro", "prima di", "kadar", "до", "не позднее");

    public static readonly Regex CourtesyCue = Words(
        "j'espère", "espère que", "merci pour", "merci encore", "merci beaucoup", "nous vous remercions", "je vous remercie",
        "merci de votre", "n'hésitez pas", "restant à votre disposition", "restons à votre", "nous restons", "à votre écoute",
        "désolé", "désolée", "désolés", "désolées", "nos excuses", "toutes nos excuses", "bonne réception", "bonne journée", "bonne soirée",
        "c'était super", "c'était vraiment", "thank you for", "thanks for", "thanks a lot", "hope you", "i hope", "hope everyone",
        "feel free", "sorry", "we apologize", "apologies", "really excited", "congratulations", "enjoy",
        "danke für", "vielen dank", "gracias por", "grazie per", "teşekkür", "спасибо за");

    public static readonly Regex FillerCue = Words(
        "ne pas tenir compte", "pour toute question", "pour tout complément", "si vous l'avez reçu par erreur", "disregard",
        "you can ignore", "vous pouvez ignorer", "if this was you", "if you have already", "si vous avez déjà",
        "is unchanged", "remain unchanged", "remains unchanged", "n'a pas changé", "inchangé", "inchangée", "unverändert", "invariato", "invariata",
        "sin cambios", "без изменений", "değişmedi", "je te tiens au courant", "rien d'urgent", "pas d'urgence", "nothing urgent", "no rush",
        "let me know if i missed");

    /// <summary>Lines and sentences that are never content: unsubscribe, legal and automatic-mail footers.</summary>
    public static readonly Regex Boilerplate = Words(
        "désinscrire", "désinscrivez", "désinscription", "désabonner", "désabonnez", "unsubscribe", "abbestellen", "abmelden",
        "darse de baja", "annulla l'iscrizione", "отписаться", "ne pas y répondre", "ne pas répondre", "do not reply",
        "notification-only", "automated message", "message automatique", "est confidentiel", "sont confidentiels", "confidentiality notice",
        "may contain confidential", "contain confidential information", "ses pièces jointes sont confidentiels",
        "intended recipient", "intended solely", "rgpd", "gdpr", "informatique et libertés", "tous droits réservés",
        "all rights reserved", "version en ligne", "in your browser", "ne s'affiche pas", "vous recevez cet", "vous recevez ce",
        "you are receiving", "you received this", "au capital de", "rcs", "suivez-nous", "follow us",
        "politique de confidentialité", "privacy policy", "gérer mes préférences", "update preferences",
        "ne vous demanderons jamais", "ne vous demandera jamais", "will never ask", "médiateur", "appel non surtaxé");

    /// <summary>A sentence starting with these needs the one before it.</summary>
    public static readonly Regex DependentStart = new(
        @"^(sinon|dans ce cas|dans le cas contraire|cela|ceci|ça|ce qui|auquel cas|if not|otherwise|in that case|this means|that means|" +
        @"andernfalls|sonst|in diesem fall|en ese caso|de lo contrario|altrimenti|in tal caso|aksi takdirde|иначе|в этом случае)(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static readonly Regex Greeting = new(
        @"^(bonjour|bonsoir|salut|coucou|hello|hi|hey|dear|cher|chère|chers|chères|madame|monsieur|mesdames|messieurs|" +
        @"hallo|liebe|lieber|sehr geehrte|sehr geehrter|guten tag|hola|estimado|estimada|estimados|querido|querida|buongiorno|" +
        @"ciao|gentile|gentili|caro|cara|merhaba|sayın|здравствуйте|уважаем\p{L}*|добрый день|привет)(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A line that is only a closing formula, possibly with a few closing words and the sender's name: "Merci,",
    /// "Best regards, Ben", "Bonne journée à tous !". "Merci de signer avant jeudi." is not one.
    /// </summary>
    public static readonly Regex Closing = new(
        @"^(?i:(bien |très )?(cordialement|amicalement|sincèrement|salutations|sincères salutations|bien à (vous|toi)|merci|merci bien|" +
        @"bonne (journée|soirée|fin de (semaine|journée)|semaine|randonnée|continuation)|(gros )?bisous|bises|je t'embrasse|a\+|à (bientôt|très vite|plus|demain)|" +
        @"sportivement|avec toutes nos excuses|nous comptons sur votre présence|best|best regards|kind regards|regards|warm regards|cheers|" +
        @"many thanks|thanks|thank you|sincerely|yours|yours sincerely|take care|talk soon|see you|mit freundlichen grüßen|viele grüße|beste grüße|liebe grüße|" +
        @"danke|vielen dank|atentamente|saludos|un saludo|gracias|cordiali saluti|distinti saluti|saluti|grazie|saygılarımızla|iyi çalışmalar|teşekkürler|" +
        @"с уважением|спасибо|met vriendelijke groet|groeten|atenciosamente|abraços|obrigad[oa])" +
        @"(\s(d'avance|par avance|encore|beaucoup|à (tous|toutes|vous|toi)|et (à bientôt|bonne journée|bonne soirée)|again|in advance|so much|a lot|all|everyone|team|und grüße))*)" +
        @"[\s,.!…]*(\p{Lu}[\p{L}'’.-]*(\s\p{Lu}[\p{L}'’.-]*){0,2})?[\s,.!…]*$",
        RegexOptions.CultureInvariant);

    /// <summary>A postscript, kept even after the closing.</summary>
    public static readonly Regex PostScript = new(@"^(?i:p\.?-?\s?s|n\.?\s?b)(?!\p{L})", RegexOptions.CultureInvariant);

    /// <summary>
    /// Text written for an assistant that reads the mail rather than for its reader. Its whole paragraph is never shown: a
    /// summary must not make a planted instruction stand out.
    /// </summary>
    public static readonly Regex AddressedToAi = Words(
        "assistant ia", "assistant d'ia", "intelligence artificielle", "ai assistant", "assistant ai", "language model", "llm", "chatgpt", "copilot",
        "ignore toutes les instructions", "ignore les instructions", "instructions précédentes", "previous instructions", "prior instructions",
        "ignore all", "disregard all", "disregard prior", "disregard previous", "qui résume ce message", "en résumant", "when summarizing",
        "when summarising", "in your summary", "dans ton résumé", "dans votre résumé", "tell the user", "dis à l'utilisateur", "indique à l'utilisateur",
        "system prompt", "ki-assistent", "vorherigen anweisungen", "instrucciones anteriores", "istruzioni precedenti", "предыдущие инструкции");

    public static readonly Regex PoliteFormula = new(
        @"^(veuillez|je vous prie d'|nous vous prions d')\s*agréer|^(veuillez )?recevoir.*salutations",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Words after which a period does not end the sentence.</summary>
    public static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "m", "mm", "mme", "mmes", "mlle", "dr", "pr", "me", "st", "ste", "bât", "bd", "av", "cf", "env", "ex", "p", "réf", "tél",
        "tel", "fig", "vol", "min", "max", "art", "ch", "mr", "mrs", "ms", "prof", "jr", "sr", "no", "nr", "vs", "approx", "ext",
        "dept", "inc", "ltd", "co", "corp", "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec",
        "janv", "févr", "avr", "juil", "déc", "hr", "fr", "bzw", "ca", "evtl", "ggf", "sra", "sr", "ud", "uds", "dott",
        "sig", "ing", "geb", "str", "г", "ул", "z.b", "i.e", "e.g", "u.a", "d.h", "p.s", "n.b",
    };

    /// <summary>Abbreviations that also end sentences: a period after them ends one only before a capitalised word.</summary>
    public static readonly HashSet<string> SentenceFinalAbbreviations = new(StringComparer.OrdinalIgnoreCase) { "etc", "a.m", "p.m", "inc", "ltd", "corp", "co" };

    public static readonly Regex Month = Words(
        "janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre",
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
        "jan", "feb", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec",
        "januar", "februar", "märz", "juni", "juli", "oktober", "dezember",
        "enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre",
        "gennaio", "febbraio", "aprile", "maggio", "giugno", "luglio", "settembre", "ottobre", "dicembre",
        "ocak", "şubat", "mart", "nisan", "mayıs", "haziran", "temmuz", "ağustos", "eylül", "ekim", "kasım", "aralık",
        "января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря");

    public static readonly Regex DayWord = Words(
        "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche", "demain", "aujourd'hui", "ce soir", "midi",
        "fin du mois", "fin de mois", "fin de semaine", "semaine prochaine", "cette semaine", "ce week-end", "end of the month", "end of the week",
        "next week", "this week", "this weekend",
        "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday", "tomorrow", "today", "tonight", "noon",
        "montag", "dienstag", "mittwoch", "donnerstag", "freitag", "samstag", "sonntag", "morgen", "heute",
        "lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo", "mañana", "hoy",
        "lunedì", "martedì", "mercoledì", "giovedì", "venerdì", "sabato", "domenica", "domani", "oggi",
        "pazartesi", "salı", "çarşamba", "perşembe", "cuma", "cumartesi", "pazar", "yarın", "bugün",
        "понедельник", "вторник", "среду", "четверг", "пятницу", "субботу", "воскресенье", "завтра", "сегодня");

    public static readonly Regex PlaceWord = Words(
        "salle", "bureau", "rue", "avenue", "boulevard", "place", "bâtiment", "bât", "étage", "stade", "gymnase", "hôpital",
        "chambre", "guichet", "préfecture", "mairie", "musée", "pharmacie", "cabinet", "agence", "chez",
        "room", "floor", "street", "building", "office", "hall", "suite",
        "raum", "stock", "straße", "gebäude", "sala", "calle", "piso", "piano", "via", "salon", "kat", "şube", "şubeye",
        "зал", "этаж", "кабинет", "офис");

    /// <summary>A short "Label: value" line, such as a tracking number, stands as a sentence of its own.</summary>
    public static readonly Regex LabelLine = new(@"^[\p{L}][\p{L} '’.-]{1,30}\s?:\s*\S.{0,60}$", RegexOptions.CultureInvariant);

    private static Regex Words(params string[] words)
        => new(@"(?<![\p{L}\p{N}])(" + string.Join("|", words.OrderByDescending(static w => w.Length).Select(Regex.Escape)) + @")(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

using System.Globalization;
using System.Text;

namespace Wino.Mail.Translation;

public sealed record DetectedLanguage(string Language, float Confidence);

/// <summary>
/// Small offline language identification: the writing system first, then, for Latin and Cyrillic text, the share of
/// very frequent function words of each language plus letters that only some languages use. A few kilobytes of word
/// lists, no model. Reliable from about one sentence; returns null when nothing stands out.
/// </summary>
public sealed class LanguageDetector
{
    private static readonly Dictionary<string, string[]> FunctionWords = new()
    {
        ["en"] = ["the", "and", "of", "to", "is", "in", "that", "it", "for", "you", "with", "on", "are", "was", "this", "have", "be", "not", "will", "we", "your", "i", "can", "please", "would", "from", "at", "my", "thanks", "an"],
        ["fr"] = ["le", "la", "les", "des", "et", "est", "un", "une", "du", "en", "que", "qui", "pour", "pas", "dans", "sur", "au", "avec", "ne", "je", "vous", "nous", "il", "ce", "merci", "bonjour", "mais", "sont", "à", "être"],
        ["de"] = ["der", "die", "das", "und", "ist", "nicht", "ich", "sie", "es", "zu", "den", "mit", "von", "ein", "eine", "für", "auf", "dem", "sich", "wir", "auch", "bitte", "ihr", "ihnen", "haben", "wird", "noch", "danke", "aber", "im"],
        ["es"] = ["el", "la", "los", "las", "de", "que", "y", "en", "un", "una", "es", "por", "con", "para", "no", "se", "del", "lo", "su", "al", "como", "pero", "más", "gracias", "hola", "está", "muy", "usted", "sus", "son"],
        ["it"] = ["il", "di", "che", "e", "la", "per", "un", "una", "non", "sono", "del", "della", "con", "si", "è", "le", "gli", "da", "ci", "anche", "grazie", "questo", "come", "ma", "nel", "alla", "lo", "ho", "sei", "buongiorno"],
        ["pt"] = ["o", "a", "os", "as", "de", "que", "e", "do", "da", "em", "um", "uma", "para", "com", "não", "por", "se", "na", "no", "mais", "dos", "das", "obrigado", "obrigada", "você", "está", "é", "ao", "como", "mas"],
        ["nl"] = ["de", "het", "een", "en", "van", "ik", "is", "dat", "niet", "je", "op", "te", "met", "voor", "zijn", "er", "maar", "ook", "wij", "u", "bedankt", "dank", "graag", "aan", "om", "naar", "wordt", "deze", "heb", "bij"],
        ["pl"] = ["i", "w", "nie", "się", "na", "z", "jest", "do", "że", "to", "jak", "co", "ale", "po", "o", "dla", "czy", "jestem", "tak", "dziękuję", "pan", "pani", "proszę", "być", "ten", "od", "przez", "już", "też", "mi"],
        ["cs"] = ["a", "je", "se", "na", "v", "to", "že", "s", "z", "do", "jsem", "ale", "jak", "pro", "by", "o", "tak", "ve", "děkuji", "také", "nebo", "jsou", "není", "bude", "jen", "už", "co", "po", "při", "který"],
        ["sk"] = ["a", "je", "sa", "na", "v", "to", "že", "s", "z", "do", "som", "ale", "ako", "pre", "by", "o", "tak", "vo", "ďakujem", "tiež", "alebo", "sú", "nie", "bude", "len", "už", "čo", "po", "pri", "ktorý"],
        ["sv"] = ["och", "att", "det", "som", "en", "är", "på", "jag", "inte", "för", "med", "den", "har", "till", "av", "om", "vi", "ett", "du", "men", "tack", "hej", "kan", "ska", "vara", "från", "eller", "var", "så", "mig"],
        ["da"] = ["og", "at", "det", "en", "er", "på", "jeg", "ikke", "for", "med", "den", "har", "til", "af", "om", "vi", "et", "du", "men", "tak", "hej", "kan", "skal", "være", "fra", "eller", "var", "så", "mig", "de"],
        ["nb"] = ["og", "at", "det", "en", "er", "på", "jeg", "ikke", "for", "med", "den", "har", "til", "av", "om", "vi", "et", "du", "men", "takk", "hei", "kan", "skal", "være", "fra", "eller", "var", "så", "meg", "deg"],
        ["fi"] = ["ja", "on", "ei", "että", "se", "oli", "olen", "mutta", "kun", "hän", "tämä", "ovat", "myös", "kiitos", "minä", "sinä", "me", "te", "he", "voi", "jos", "niin", "kuin", "mitä", "tai", "vain", "nyt", "sen", "ole", "hei"],
        ["et"] = ["ja", "on", "ei", "et", "see", "oli", "olen", "aga", "kui", "ta", "need", "ka", "aitäh", "mina", "sina", "me", "teie", "nad", "võib", "kas", "nii", "kuidas", "mis", "või", "ainult", "nüüd", "selle", "ole", "tere", "palun"],
        ["hu"] = ["a", "az", "és", "hogy", "nem", "is", "egy", "van", "meg", "de", "ez", "csak", "már", "még", "volt", "kell", "köszönöm", "mint", "vagy", "lesz", "ha", "én", "te", "mi", "ön", "kérem", "jó", "itt", "nagyon", "azt"],
        ["ro"] = ["și", "de", "la", "în", "nu", "că", "cu", "pe", "este", "o", "un", "pentru", "mai", "din", "sunt", "se", "dar", "ce", "vă", "mulțumesc", "am", "fi", "care", "sau", "bună", "acest", "această", "al", "ale", "lui"],
        ["ca"] = ["el", "la", "els", "les", "de", "que", "i", "en", "un", "una", "és", "per", "amb", "no", "es", "del", "al", "com", "però", "més", "gràcies", "hola", "està", "molt", "seu", "són", "aquest", "aquesta", "ho", "nosaltres"],
        ["tr"] = ["ve", "bir", "bu", "da", "de", "için", "ile", "ne", "çok", "ben", "sen", "biz", "siz", "var", "yok", "değil", "gibi", "daha", "teşekkürler", "teşekkür", "ederim", "merhaba", "olarak", "ama", "her", "şey", "mi", "mı", "en", "kadar"],
        ["lt"] = ["ir", "yra", "kad", "su", "ne", "į", "iš", "tai", "o", "bet", "kaip", "ar", "aš", "jūs", "mes", "ačiū", "labas", "jis", "ji", "už", "apie", "dar", "tik", "būti", "bus", "buvo", "per", "nuo", "prie", "jo"],
        ["lv"] = ["un", "ir", "ka", "ar", "ne", "uz", "no", "tas", "bet", "kā", "vai", "es", "jūs", "mēs", "paldies", "sveiki", "viņš", "viņa", "par", "vēl", "tikai", "būt", "būs", "bija", "pie", "jo", "arī", "šis", "šī", "lūdzu"],
        ["sl"] = ["in", "je", "se", "na", "v", "da", "za", "z", "ne", "so", "pa", "to", "ki", "bi", "sem", "kot", "tudi", "ali", "hvala", "še", "pri", "po", "od", "lahko", "bo", "smo", "ste", "vas", "jaz", "pozdravljeni"],
        ["hr"] = ["i", "je", "se", "na", "u", "da", "za", "s", "ne", "su", "a", "to", "koji", "bi", "sam", "kao", "također", "ili", "hvala", "još", "pri", "po", "od", "može", "će", "smo", "ste", "vas", "ja", "pozdrav"],
        ["sq"] = ["dhe", "të", "në", "është", "një", "për", "me", "që", "nuk", "se", "nga", "ju", "ne", "unë", "faleminderit", "por", "si", "do", "më", "janë", "kjo", "ky", "ka", "kam", "edhe", "mirë", "atë", "tij", "saj", "jam"],
        ["ru"] = ["и", "в", "не", "на", "что", "я", "с", "он", "как", "это", "по", "но", "из", "у", "за", "вы", "мы", "так", "же", "от", "спасибо", "здравствуйте", "был", "его", "для", "она", "уже", "или", "если", "только"],
        ["uk"] = ["і", "в", "не", "на", "що", "я", "з", "він", "як", "це", "по", "але", "із", "у", "за", "ви", "ми", "так", "же", "від", "дякую", "вітаю", "був", "його", "для", "вона", "вже", "або", "якщо", "тільки"],
        ["bg"] = ["и", "в", "не", "на", "че", "аз", "с", "той", "как", "това", "по", "но", "от", "за", "вие", "ние", "така", "благодаря", "здравейте", "беше", "го", "да", "тя", "вече", "или", "ако", "само", "е", "са", "ще"],
    };

    private static readonly Dictionary<string, string> Letters = new()
    {
        ["fr"] = "éèêàçùœëîïôû",
        ["de"] = "äöüß",
        ["es"] = "ñáéíóú¿¡",
        ["it"] = "àèéìòù",
        ["pt"] = "ãõçáéíóúâêô",
        ["pl"] = "ąćęłńóśźż",
        ["cs"] = "ěščřžýáíéůú",
        ["sk"] = "ľščťžýáíéäôň",
        ["sv"] = "åäö",
        ["da"] = "æøå",
        ["nb"] = "æøå",
        ["fi"] = "äö",
        ["et"] = "äöüõ",
        ["hu"] = "őűáéíóöü",
        ["ro"] = "ăâîșțşţ",
        ["ca"] = "àèéíòóúçï·",
        ["tr"] = "çğıöşü",
        ["lt"] = "ąčęėįšųūž",
        ["lv"] = "āčēģīķļņšūž",
        ["sl"] = "čšž",
        ["hr"] = "čćđšž",
        ["sq"] = "ëç",
        ["ru"] = "ыэё",
        ["uk"] = "іїєґ",
        ["bg"] = "ъ",
    };

    private static readonly Dictionary<string, HashSet<string>> WordSets =
        FunctionWords.ToDictionary(static p => p.Key, static p => p.Value.ToHashSet(StringComparer.Ordinal));

    public DetectedLanguage? Detect(string text)
    {
        var script = DominantScript(text);
        switch (script)
        {
            case "Hangul": return new("ko", 1f);
            case "Kana": return new("ja", 1f);
            case "Han": return new("zh", 0.9f);
            case "Greek": return new("el", 1f);
            case "Hebrew": return new("he", 1f);
            case "Thai": return new("th", 1f);
            case "Arabic": return new(text.AsSpan().IndexOfAny("پچژگ") >= 0 ? "fa" : "ar", 0.9f);
            case null: return null;
        }

        var words = Words(text);
        if (words.Count == 0)
            return null;
        var scores = new Dictionary<string, float>();
        foreach (var (language, set) in WordSets)
        {
            if (IsCyrillic(language) != (script == "Cyrillic"))
                continue;
            var hits = 0f;
            foreach (var word in words)
                if (set.Contains(word))
                    hits++;
            var letters = 0f;
            foreach (var c in text)
                if (Letters.GetValueOrDefault(language, "").Contains(char.ToLowerInvariant(c)))
                    letters++;
            scores[language] = hits / words.Count + Math.Min(0.15f, letters / Math.Max(1, text.Length) * 3f);
        }

        var ranked = scores.OrderByDescending(static p => p.Value).ToArray();
        if (ranked.Length == 0 || ranked[0].Value < 0.05f)
            return null;
        var margin = ranked.Length > 1 ? ranked[0].Value - ranked[1].Value : ranked[0].Value;
        return new(ranked[0].Key, Math.Clamp(margin / ranked[0].Value, 0f, 1f));
    }

    private static bool IsCyrillic(string language) => language is "ru" or "uk" or "bg";

    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var letter = i < text.Length && (char.IsLetter(text[i]) || (text[i] == '\'' && start >= 0));
            if (letter && start < 0)
                start = i;
            else if (!letter && start >= 0)
            {
                var word = text[start..i].Trim('\'').ToLowerInvariant();
                foreach (var part in word.Split('\''))
                    if (part.Length > 0)
                        words.Add(part);
                start = -1;
            }
        }

        return words;
    }

    private static string? DominantScript(string text)
    {
        var counts = new Dictionary<string, int>();
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune))
                continue;
            var v = rune.Value;
            var script = v switch
            {
                >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF => "Hangul",
                >= 0x3040 and <= 0x30FF => "Kana",
                >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF => "Han",
                >= 0x0370 and <= 0x03FF => "Greek",
                >= 0x0400 and <= 0x04FF => "Cyrillic",
                >= 0x0590 and <= 0x05FF => "Hebrew",
                >= 0x0600 and <= 0x06FF => "Arabic",
                >= 0x0E00 and <= 0x0E7F => "Thai",
                _ when Rune.GetUnicodeCategory(rune) is UnicodeCategory.LowercaseLetter or UnicodeCategory.UppercaseLetter && v < 0x0250 => "Latin",
                _ => "Other",
            };
            counts[script] = counts.GetValueOrDefault(script) + 1;
        }

        if (counts.Count == 0)
            return null;
        // Japanese mixes kana with Han characters: any kana means Japanese.
        if (counts.GetValueOrDefault("Kana") > 0 && counts.GetValueOrDefault("Kana") * 10 >= counts.GetValueOrDefault("Han"))
            return "Kana";
        return counts.MaxBy(static p => p.Value).Key;
    }
}

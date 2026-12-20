#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wino.Mail.Contracts.Intelligence;
using Wino.Services.Extensions;

namespace Wino.Services.Intelligence;

/// <summary>One message's classification as the app accepts it: its own label names, priority values and action kinds only.</summary>
internal sealed record SortingClassification(IReadOnlyList<string> Labels, string Priority, bool IncludeInBriefing, IReadOnlyList<string> Hints);

/// <summary>One message's briefing entry as the app accepts it: plain text, bounded, and actions whose values pass the checks.</summary>
internal sealed record SortingEnrichment(string Headline, string Summary, IReadOnlyList<MailSmartAction> Actions);

/// <summary>
/// Reads the model's answers. Tolerant of harmless noise (a code fence, text before or after the JSON, one object per
/// line or an array, a reasoning block), strict about content: labels, priorities and action kinds come from the app's
/// own lists, text is plain and bounded, and every code, number, amount and currency of an action must be written in the
/// mail that was sent. Anything else is dropped; an answer that cannot be read gives nothing.
/// </summary>
internal static partial class MailSortingAnswers
{
    public const int MaxLabels = 3;
    public const int MaxActions = 3;
    public const int HeadlineLength = 80;
    public const int SummaryLength = 240;
    private const int EvidenceLength = 160;
    private const int ShortTextLength = 80;
    private const int LongTextLength = 200;
    private const int MaxAnswerCharacters = 200_000;

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 };

    private static readonly Dictionary<string, string> LabelNames = Enum.GetValues<MailSmartLabel>()
        .ToDictionary(static label => label.ToString().ToLowerInvariant(), static label => label.ToString().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Priorities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["low"] = "low", ["normal"] = "normal", ["medium"] = "normal", ["moderate"] = "normal",
        ["high"] = "high", ["urgent"] = "urgent", ["critical"] = "urgent",
    };

    private static readonly Dictionary<string, SmartActionKind> Kinds = Enum.GetValues<SmartActionKind>()
        .ToDictionary(SmartActionKindIds.Get, static kind => kind, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> CurrencySymbols = new(StringComparer.Ordinal)
    {
        ["€"] = "EUR", ["$"] = "USD", ["£"] = "GBP", ["¥"] = "JPY", ["CHF"] = "CHF", ["Fr."] = "CHF",
    };

    // ---- classification ------------------------------------------------------------

    /// <summary>
    /// The classifications in <paramref name="answer"/> for the ids of the request. An id that appears twice with
    /// different content, or whose priority is not one of the app's values, is left out.
    /// </summary>
    public static Dictionary<string, SortingClassification> ReadClassifications(string answer, IReadOnlyCollection<string> ids)
    {
        var expected = new HashSet<string>(ids, StringComparer.Ordinal);
        var found = new Dictionary<string, SortingClassification>(StringComparer.Ordinal);
        var refused = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in ReadObjects(answer))
        {
            if (Text(item, "id") is not { } rawId || NormalizeId(rawId) is not { } id || !expected.Contains(id) || refused.Contains(id))
                continue;

            var classification = ReadClassification(item);
            if (classification is null || (found.TryGetValue(id, out var earlier) && !SameClassification(earlier, classification)))
            {
                found.Remove(id);
                refused.Add(id);
                continue;
            }

            found[id] = classification;
        }

        return found;
    }

    private static SortingClassification? ReadClassification(JsonElement item)
    {
        if (Text(item, "priority") is not { } rawPriority || !Priorities.TryGetValue(rawPriority.Trim(), out var priority))
            return null;

        var labels = Words(item, "labels", "label")
            .Select(static word => word.Trim().TrimStart('#').ToLowerInvariant())
            .Where(LabelNames.ContainsKey)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxLabels)
            .ToList();

        var hints = Words(item, "hints", "hint")
            .Select(static word => Kinds.TryGetValue(word.Trim(), out var kind) ? SmartActionKindIds.Get(kind) : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new SortingClassification(labels, priority, Flag(item, "briefing", "includeInBriefing"), hints);
    }

    private static bool SameClassification(SortingClassification a, SortingClassification b)
        => a.Priority == b.Priority && a.IncludeInBriefing == b.IncludeInBriefing && a.Labels.SequenceEqual(b.Labels) && a.Hints.SequenceEqual(b.Hints);

    private static string? NormalizeId(string id)
    {
        var trimmed = id.Trim().Trim('"', '\'', '[', ']', '#', '<', '>');
        return trimmed.Length is > 0 and <= 16 ? trimmed : null;
    }

    // ---- enrichment ----------------------------------------------------------------

    /// <summary>
    /// The briefing entry in <paramref name="answer"/>, or null when it has no readable headline. <paramref name="source"/>
    /// is the text that was sent (subject and body): every code, number, amount and currency of an action must be in it; link fields are always left empty.
    /// </summary>
    public static SortingEnrichment? ReadEnrichment(string answer, string source, DateTimeOffset now)
    {
        foreach (var item in ReadObjects(answer))
        {
            var headline = CleanText(Text(item, "headline", "title"), HeadlineLength);
            if (headline.Length == 0)
                continue;

            var summary = CleanText(Text(item, "summary"), SummaryLength);
            var actions = new List<MailSmartAction>();
            if (Property(item, "actions") is { ValueKind: JsonValueKind.Array } list)
            {
                var context = new ActionContext(source, now);
                foreach (var entry in list.EnumerateArray())
                {
                    if (actions.Count >= MaxActions)
                        break;
                    if (entry.ValueKind == JsonValueKind.Object && ReadAction(entry, context) is { } action)
                        actions.Add(action);
                }
            }

            return new SortingEnrichment(headline, summary, actions);
        }

        return null;
    }

    private sealed class ActionContext(string source, DateTimeOffset now)
    {
        public string Source { get; } = source;
        public string CompactSource { get; } = Compact(source);
        public DateTimeOffset Now { get; } = now;
    }

    private static MailSmartAction? ReadAction(JsonElement item, ActionContext context)
    {
        if (Text(item, "kind", "type") is not { } rawKind || !Kinds.TryGetValue(rawKind.Trim(), out var kind))
            return null;

        var evidence = CleanText(Text(item, "evidence"), EvidenceLength);
        return kind switch
        {
            SmartActionKind.OneTimeCode => ReadCode(item, context, evidence),
            SmartActionKind.CalendarEvent => ReadEvent(item, context, evidence),
            SmartActionKind.Shipment => ReadShipment(item, context, evidence),
            SmartActionKind.PaymentDue => ReadPayment(item, context, evidence),
            SmartActionKind.Booking => ReadBooking(item, context, evidence),
            SmartActionKind.Order => ReadOrder(item, context, evidence),
            SmartActionKind.Task => CleanText(Text(item, "text"), LongTextLength) is { Length: > 0 } text
                ? new TaskAction(evidence, text, Day(item, context, "dueDate")) : null,
            SmartActionKind.SuggestedReply => CleanText(Text(item, "text"), LongTextLength) is { Length: > 0 } reply &&
                                              Enum.TryParse<SuggestedReplyIntent>(Text(item, "intent") ?? "acknowledge", true, out var intent) &&
                                              Enum.IsDefined(intent) && !IsNumber(Text(item, "intent"))
                ? new SuggestedReplyAction(evidence, reply, intent) : null,
            SmartActionKind.FollowUp => new FollowUpAction(evidence),
            SmartActionKind.SecurityNotice => ReadSecurity(item, context, evidence),
            _ => null,
        };
    }

    private static OneTimeCodeAction? ReadCode(JsonElement item, ActionContext context, string evidence)
    {
        if (Reference(item, context, 4, 12, "code") is not { } code)
            return null;

        var minutes = Number(item, "expiresInMinutes") is { } value && value is >= 1 and <= 1_440 ? (int?)value : null;
        return new OneTimeCodeAction(evidence, code, CleanText(Text(item, "purpose"), ShortTextLength), minutes);
    }

    private static CalendarEventAction? ReadEvent(JsonElement item, ActionContext context, string evidence)
    {
        var title = CleanText(Text(item, "title"), LongTextLength / 2);
        if (title.Length == 0 || Moment(item, context, "start") is not { } start)
            return null;

        var end = Moment(item, context, "end") is { } value && value >= start && value - start <= TimeSpan.FromDays(31) ? value : (DateTime?)null;
        var zone = Text(item, "timeZone") is { Length: > 0 and <= 64 } id && TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out _) ? id.Trim() : null;
        return new CalendarEventAction(evidence, title, start, end, Flag(item, "allDay"), zone,
            Optional(CleanText(Text(item, "location"), LongTextLength / 2)), null);
    }

    private static ShipmentAction? ReadShipment(JsonElement item, ActionContext context, string evidence)
    {
        var number = Reference(item, context, 6, 40, "trackingNumber");
        return number is null
            ? null
            : new ShipmentAction(evidence, Optional(CleanText(Text(item, "carrier"), ShortTextLength)), number, null, Day(item, context, "expectedDelivery"));
    }

    private static PaymentDueAction? ReadPayment(JsonElement item, ActionContext context, string evidence)
    {
        var amount = Amount(item, context, "amount");
        var due = Day(item, context, "dueDate");
        return amount is null && due is null
            ? null
            : new PaymentDueAction(evidence, Optional(CleanText(Text(item, "payee"), ShortTextLength)), amount,
                amount is null ? null : Currency(item, context), due, null);
    }

    private static BookingAction? ReadBooking(JsonElement item, ActionContext context, string evidence)
    {
        var code = Reference(item, context, 4, 20, "confirmationCode");
        var reference = Reference(item, context, 4, 40, "reference");
        var start = Moment(item, context, "start");
        if (code is null && reference is null && start is null)
            return null;

        var bookingKind = Enum.TryParse<BookingKind>(Text(item, "bookingKind") ?? "other", true, out var parsed) && Enum.IsDefined(parsed) && !IsNumber(Text(item, "bookingKind"))
            ? parsed
            : BookingKind.Other;
        var end = Moment(item, context, "end") is { } value && (start is null || value >= start) ? value : (DateTime?)null;
        return new BookingAction(evidence, bookingKind, Optional(CleanText(Text(item, "provider"), ShortTextLength)), code, reference, start, end,
            Optional(CleanText(Text(item, "location"), LongTextLength / 2)));
    }

    private static OrderAction? ReadOrder(JsonElement item, ActionContext context, string evidence)
    {
        var number = Reference(item, context, 3, 40, "orderNumber");
        var total = Amount(item, context, "total");
        return number is null && total is null
            ? null
            : new OrderAction(evidence, Optional(CleanText(Text(item, "merchant"), ShortTextLength)), number, total,
                total is null ? null : Currency(item, context), Day(item, context, "returnBy"));
    }

    private static SecurityNoticeAction? ReadSecurity(JsonElement item, ActionContext context, string evidence)
    {
        var raw = Text(item, "event");
        var kind = raw is not null && !IsNumber(raw) && Enum.TryParse<SecurityEventKind>(raw, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : SecurityEventKind.Other;
        return new SecurityNoticeAction(evidence, Optional(CleanText(Text(item, "service"), ShortTextLength)), kind, Moment(item, context, "occurredAt"));
    }

    // ---- value checks --------------------------------------------------------------

    /// <summary>
    /// A code or reference: letters, digits and dashes only, of a bounded length, written in the mail as a whole word. The
    /// value kept is the mail's own text, so a model that changes its case or cuts a longer number gives nothing to copy.
    /// </summary>
    private static string? Reference(JsonElement item, ActionContext context, int minLength, int maxLength, string name)
    {
        var value = Text(item, name)?.Trim();
        if (value is null || value.Length < minLength || value.Length > maxLength || !ReferenceShape().IsMatch(value))
            return null;

        var source = context.Source;
        for (var index = source.IndexOf(value, StringComparison.OrdinalIgnoreCase); index >= 0;
             index = source.IndexOf(value, index + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = index + value.Length;
            if ((index == 0 || !IsWordCharacter(source[index - 1])) && (end == source.Length || !IsWordCharacter(source[end])))
                return source.Substring(index, value.Length);
        }

        return null;
    }

    private static bool IsWordCharacter(char character) => char.IsLetterOrDigit(character);

    /// <summary>An amount written in the mail: digits with at most one decimal separator and two decimals.</summary>
    private static string? Amount(JsonElement item, ActionContext context, string name)
    {
        var value = Text(item, name)?.Trim();
        if (value is null || value.Length is 0 or > 20)
            return null;

        var compact = Compact(value);
        if (!AmountShape().IsMatch(compact))
            return null;

        // "1 245,80" and "1245.80" are the same amount; the mail must hold it with either separator.
        var swapped = compact.Replace(',', '\u0001').Replace('.', ',').Replace('\u0001', '.');
        return context.CompactSource.Contains(compact, StringComparison.Ordinal) || context.CompactSource.Contains(swapped, StringComparison.Ordinal)
            ? value
            : null;
    }

    /// <summary>
    /// A currency the mail itself shows, as its code or its symbol: a model that copies an example or guesses from the
    /// sender's country would turn "$49.99" into euros.
    /// </summary>
    private static string? Currency(JsonElement item, ActionContext context)
    {
        var value = Text(item, "currency")?.Trim();
        if (value is null)
            return null;

        var code = CurrencySymbols.TryGetValue(value, out var known) ? known : value.ToUpperInvariant();
        if (!CurrencyShape().IsMatch(code))
            return null;

        var shown = context.Source.Contains(code, StringComparison.OrdinalIgnoreCase) ||
                    CurrencySymbols.Any(pair => pair.Value == code && context.Source.Contains(pair.Key, StringComparison.Ordinal));
        return shown ? code : null;
    }

    /// <summary>A date and time within a year before and two years after now. With an offset it is kept in UTC; without one, as written (local to the event).</summary>
    private static DateTime? Moment(JsonElement item, ActionContext context, string name)
    {
        var value = Text(item, name)?.Trim();
        if (value is null || value.Length is < 8 or > 40)
            return null;

        DateTime moment;
        if (HasOffset().IsMatch(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset))
            moment = withOffset.UtcDateTime;
        else if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var local))
            moment = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        else
            return null;

        var now = context.Now.UtcDateTime;
        return moment >= now.AddYears(-1) && moment <= now.AddYears(2) ? moment : null;
    }

    private static DateOnly? Day(JsonElement item, ActionContext context, string name)
        => Moment(item, context, name) is { } moment ? DateOnly.FromDateTime(moment) : null;

    // ---- text ----------------------------------------------------------------------

    /// <summary>
    /// Plain text: markup becomes text, Markdown marks, control and direction-changing characters go, white space is
    /// collapsed, and the length is bounded at a word.
    /// </summary>
    public static string CleanText(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var plain = text.Contains('<') && text.Contains('>') ? MailHtmlText.ToPlainText(text) : text;
        plain = MarkdownLink().Replace(plain, "$1");
        plain = MarkdownMarks().Replace(plain, string.Empty);
        plain = LeadingMarks().Replace(plain, string.Empty);

        var builder = new StringBuilder(plain.Length);
        foreach (var character in plain)
        {
            if (char.IsControl(character) || IsInvisible(character))
                builder.Append(char.IsWhiteSpace(character) ? ' ' : '\0');
            else
                builder.Append(character);
        }

        var cleaned = Spaces().Replace(builder.Replace("\0", string.Empty).ToString(), " ").Trim();
        if (cleaned.Length <= maxLength)
            return cleaned;

        var cut = cleaned.LastIndexOf(' ', maxLength - 1, Math.Min(maxLength, 30));
        return cleaned[..(cut > 0 ? cut : MailSortingPrompts.SafeCut(cleaned, maxLength - 1))].TrimEnd(' ', ',', ';', ':') + "…";
    }

    private static bool IsInvisible(char character)
        => character is '​' or '‌' or '‍' or '‎' or '‏' or '⁠' or '﻿' ||
           character is >= '‪' and <= '‮' ||
           character is >= '⁦' and <= '⁩';

    private static string? Optional(string text) => text.Length == 0 ? null : text;

    private static string Compact(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!char.IsWhiteSpace(character) && character != ' ' && character != ' ' && character != '\'')
                builder.Append(character);
        }

        return builder.ToString();
    }

    private static bool IsNumber(string? text) => text is not null && text.Trim().Length > 0 && text.Trim().All(char.IsAsciiDigit);

    // ---- JSON ----------------------------------------------------------------------

    /// <summary>
    /// The JSON objects anywhere in the answer: alone, one per line, in an array, or in an object's array (such as
    /// "results"). Text, code fences and broken pieces around them are skipped.
    /// </summary>
    public static List<JsonElement> ReadObjects(string answer)
    {
        var objects = new List<JsonElement>();
        var text = AiTextClient.RemoveReasoning(answer);
        if (text.Length > MaxAnswerCharacters)
            text = text[..MaxAnswerCharacters];

        var index = 0;
        while (index < text.Length)
        {
            var start = text.IndexOfAny(['{', '['], index);
            if (start < 0)
                break;

            var end = FindClosing(text, start);
            if (end > start && TryParse(text.AsSpan(start, end - start + 1)) is { } root)
            {
                Collect(root, objects, 0);
                index = end + 1;
            }
            else
            {
                index = start + 1;
            }
        }

        return objects;
    }

    private static void Collect(JsonElement element, List<JsonElement> objects, int depth)
    {
        if (depth > 2)
            return;

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in element.EnumerateArray())
                Collect(entry, objects, depth + 1);
            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
            return;

        if (Property(element, "id") is not null || Property(element, "headline") is not null || Property(element, "summary") is not null || Property(element, "priority") is not null)
        {
            objects.Add(element);
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Array)
                Collect(property.Value, objects, depth + 1);
            else if (property.Value.ValueKind == JsonValueKind.Object)
                Collect(property.Value, objects, depth + 1);
        }
    }

    private static JsonElement? TryParse(ReadOnlySpan<char> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json.ToString(), ReadOptions);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The index of the bracket that closes the one at <paramref name="start"/>, skipping strings; -1 when none does.</summary>
    private static int FindClosing(string text, int start)
    {
        var depth = 0;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var character = text[i];
            if (inString)
            {
                if (character == '\\')
                    i++;
                else if (character == '"')
                    inString = false;
                continue;
            }

            switch (character)
            {
                case '"':
                    inString = true;
                    break;
                case '{' or '[':
                    depth++;
                    break;
                case '}' or ']':
                    if (--depth == 0)
                        return i;
                    break;
            }
        }

        return -1;
    }

    private static JsonElement? Property(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var property in item.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        return null;
    }

    private static string? Text(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (Property(item, name) is { } value)
            {
                return value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number => value.GetRawText(),
                    _ => null,
                };
            }
        }

        return null;
    }

    private static int? Number(JsonElement item, string name)
        => Property(item, name) is { } value && (value.ValueKind == JsonValueKind.Number ? value.TryGetInt32(out var number) : int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number))
            ? number
            : null;

    private static bool Flag(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (Property(item, name) is not { } value)
                continue;

            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.Number => value.TryGetInt32(out var number) && number == 1,
                JsonValueKind.String => value.GetString()?.Trim().ToLowerInvariant() is "true" or "yes" or "oui" or "1",
                _ => false,
            };
        }

        return false;
    }

    private static IEnumerable<string> Words(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (Property(item, name) is not { } value)
                continue;

            if (value.ValueKind == JsonValueKind.Array)
                return value.EnumerateArray().Where(static entry => entry.ValueKind == JsonValueKind.String).Select(static entry => entry.GetString() ?? string.Empty).ToList();
            if (value.ValueKind == JsonValueKind.String)
                return (value.GetString() ?? string.Empty).Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return Array.Empty<string>();
        }

        return Array.Empty<string>();
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9\-]*[A-Za-z0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceShape();

    [GeneratedRegex(@"^\d{1,9}([.,]\d{3})*([.,]\d{1,2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex AmountShape();

    [GeneratedRegex(@"^[A-Z]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyShape();

    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HasOffset();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\*\*|__|`+|~~", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownMarks();

    [GeneratedRegex(@"^\s*(#{1,6}\s+|[-*•>]\s+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingMarks();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}

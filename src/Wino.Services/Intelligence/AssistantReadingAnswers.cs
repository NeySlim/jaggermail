#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Wino.Agent.Runtime.Plan;
using Wino.Agent.Runtime.Reading;
using Wino.Agent.Runtime.Resolve;
using Wino.Mail.Api.Contracts.Assistant;

namespace Wino.Services.Intelligence;

/// <summary>
/// Reads the provider's answer to an assistant request into a reading the runtime resolves on the device. Parsing is
/// tolerant (text or reasoning around the JSON, a code block, trailing commas); checking is strict: every command and
/// field must be one the app supports, of the right type and size, and every name, address or word must come from what
/// the user typed (or, for an account or folder, be a name the device sent and the user's words point to). One bad
/// command refuses the whole answer: a request is never half run.
/// </summary>
internal static class AssistantReadingAnswers
{
    public const int MaxCommands = AssistantReading.MaxSteps;
    public const int MaxAnswerCharacters = 20_000;
    public const int MaxFieldCharacters = 200;
    public const int MaxBodyCharacters = 4_000;
    public const int MaxRecipients = 10;
    public const int MaxLatest = 500;

    private const double Confidence = 0.9;
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 8 };

    /// <summary>The actions the provider reader produces. Everything else in the catalog is "not understood" here.</summary>
    public static readonly IReadOnlySet<AgentAction> Supported = new HashSet<AgentAction>
    {
        AgentAction.SearchMail, AgentAction.MarkRead, AgentAction.MarkUnread, AgentAction.Flag, AgentAction.Unflag, AgentAction.Archive,
        AgentAction.Delete, AgentAction.MoveToFolder, AgentAction.MarkJunk, AgentAction.Unsubscribe, AgentAction.SendDrafts,
        AgentAction.CreateDraft, AgentAction.MarkFolderRead, AgentAction.EmptyFolder, AgentAction.SyncMail, AgentAction.OpenView,
    };

    private static readonly string[] Filters = ["account", "folder", "from", "text", "state", "since", "until", "which", "selected"];

    private static readonly Dictionary<AgentAction, (string[] Fields, string? Required)> Fields = new()
    {
        [AgentAction.SearchMail] = (Filters, null),
        [AgentAction.MarkRead] = (Filters, null),
        [AgentAction.MarkUnread] = (Filters, null),
        [AgentAction.Flag] = (Filters, null),
        [AgentAction.Unflag] = (Filters, null),
        [AgentAction.Archive] = (Filters, null),
        [AgentAction.Delete] = (Filters, null),
        [AgentAction.MarkJunk] = (Filters, null),
        [AgentAction.Unsubscribe] = (Filters, null),
        [AgentAction.SendDrafts] = (Filters, null),
        [AgentAction.MoveToFolder] = ([.. Filters, "destination"], "destination"),
        [AgentAction.CreateDraft] = (["account", "to", "cc", "subject", "body"], null),
        [AgentAction.MarkFolderRead] = (["account", "folder"], "folder"),
        [AgentAction.EmptyFolder] = (["account", "folder"], "folder"),
        [AgentAction.SyncMail] = (["account"], null),
        [AgentAction.OpenView] = (["view"], "view"),
    };

    // Words a model adds around commands that carry nothing the app acts on.
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "reason", "explanation", "note", "comment", "confidence", "description" };

    // The words for each well-known folder in English and French, folded (lower case, no accents). The model may write
    // any of them; the folder is taken only when the request holds one of the same folder's words, so a model cannot
    // bring in a trash, junk or other folder the user did not speak of.
    private static readonly (string Role, string[] Words)[] WellKnown =
    [
        (AssistantWellKnown.Inbox, ["inbox", "boite de reception", "reception", "boite de messagerie"]),
        (AssistantWellKnown.Sent, ["sent", "sent items", "sent mail", "envoyes", "elements envoyes", "messages envoyes"]),
        (AssistantWellKnown.Archive, ["archive", "archives"]),
        (AssistantWellKnown.Trash, ["trash", "deleted", "deleted items", "bin", "corbeille", "supprimes", "elements supprimes"]),
        (AssistantWellKnown.Junk, ["junk", "junk mail", "spam", "spams", "indesirable", "indesirables", "courrier indesirable", "pourriel", "pourriels"]),
        (AssistantWellKnown.Drafts, ["drafts", "draft", "brouillons", "brouillon"]),
    ];

    private static readonly Dictionary<string, string> States = new(StringComparer.OrdinalIgnoreCase)
    {
        ["unread"] = "unread",
        ["read"] = "read",
        ["flagged"] = "flagged",
        ["starred"] = "flagged",
        ["attachments"] = "attachment",
        ["attachment"] = "attachment",
    };

    private static readonly Dictionary<string, string> Views = new(StringComparer.OrdinalIgnoreCase)
    {
        ["calendar"] = nameof(AgentView.Calendar),
        ["tasks"] = nameof(AgentView.Tasks),
        ["contacts"] = nameof(AgentView.Contacts),
        ["settings"] = nameof(AgentView.Settings),
        ["mailRules"] = nameof(AgentView.MailRules),
    };

    /// <summary>What one request was, besides its words: the day, the app's language, the selection and the names sent.</summary>
    public sealed record Context(string Request, DateTime Today, string Language, int SelectedMails, IReadOnlyList<string> Accounts, IReadOnlyList<string> Folders);

    /// <summary>
    /// The reading of <paramref name="answer"/>, or null when no answer object can be found in it. <c>Outcome</c> is a
    /// fixed word for the log (never a value from the answer).
    /// </summary>
    public static (AssistantReading? Reading, string Outcome) Read(string answer, Context context)
    {
        if (FindAnswer(answer) is not { } root)
            return (null, "unreadable");

        if (root.ValueKind == JsonValueKind.Object && Property(root, "outOfScope") is { ValueKind: JsonValueKind.True })
            return (Refuse(context, AssistantRefusalReasons.OutOfScope), "outOfScope");

        List<JsonElement> items;
        if (root.ValueKind == JsonValueKind.Array)
            items = root.EnumerateArray().ToList();
        else if (Property(root, "commands") is { } list)
            items = list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [];
        else
            items = [root];

        if (root.ValueKind == JsonValueKind.Object && Property(root, "commands") is { ValueKind: not JsonValueKind.Array })
            return (null, "unreadable");
        if (items.Count == 0)
            return (Refuse(context, AssistantRefusalReasons.NotUnderstood), "empty");
        if (items.Count > MaxCommands)
            return (Refuse(context, AssistantRefusalReasons.NotUnderstood), "tooManyCommands");

        var builder = new Builder(context);
        foreach (var item in items)
        {
            var problem = builder.Add(item);
            if (problem is not null)
            {
                var reason = problem == "recipient" ? ReaderRefusals.RecipientNotFound : AssistantRefusalReasons.NotUnderstood;
                return (Refuse(context, reason), problem);
            }
        }

        return (builder.Build(), "commands");
    }

    private static AssistantReading Refuse(Context context, string reason)
        => new(AssistantReading.CurrentVersion, AssistantReadingKinds.Command, context.Language, new AssistantRefusal(reason, null), [], [], [], null, Confidence);

    private sealed class Builder(Context context)
    {
        private readonly List<AssistantStep> _steps = [];
        private readonly List<AssistantRef> _refs = [];
        private readonly HashSet<string> _requestWords = TextMatch.Words(context.Request).ToHashSet(StringComparer.Ordinal);
        private readonly string[] _requestSequence = TextMatch.Words(context.Request);

        public AssistantReading Build()
            => new(AssistantReading.CurrentVersion, AssistantReadingKinds.Command, context.Language, null, _steps, _refs, [], null, Confidence);

        /// <summary>Adds one command; returns a fixed word naming the problem when it cannot be taken as it is.</summary>
        public string? Add(JsonElement command)
        {
            if (command.ValueKind != JsonValueKind.Object)
                return "notAnObject";
            if (Text(command, "action") is not { } actionName || !Enum.TryParse<AgentAction>(actionName.Trim(), true, out var action)
                || !Supported.Contains(action) || !Fields.TryGetValue(action, out var spec) || !string.Equals(action.ToString(), actionName.Trim(), StringComparison.OrdinalIgnoreCase))
                return "unknownAction";

            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in command.EnumerateObject())
            {
                if (string.Equals(property.Name, "action", StringComparison.OrdinalIgnoreCase) || Ignored.Contains(property.Name))
                    continue;
                if (spec.Fields.FirstOrDefault(field => string.Equals(field, property.Name, StringComparison.OrdinalIgnoreCase)) is not { } fieldName)
                    return "fieldNotAllowed";
                if (property.Value.ValueKind == JsonValueKind.Null || (property.Value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(property.Value.GetString())))
                    continue;
                if (!values.TryAdd(fieldName, property.Value))
                    return "repeatedField";
            }

            if (spec.Required is { } required && !values.ContainsKey(required))
                return "missingField";

            var n = _steps.Count + 1;
            var args = new List<AssistantArg>();
            string? on = null;
            string? scope = null;
            var states = new List<string>();
            string? topic = null;
            var selectedWithoutSelection = false;
            var refsBefore = _refs.Count;

            foreach (var (name, value) in values)
            {
                string? problem = name switch
                {
                    "account" => AddAccount(value, args, n),
                    "folder" => AddFolder(value, "folder", args, n),
                    "destination" => AddFolder(value, "destination", args, n),
                    "from" => AddSender(value, args, n),
                    "to" or "cc" => AddRecipients(value, name, args, n),
                    "subject" => AddContent(value, "subject", MaxFieldCharacters, args, n),
                    "body" => AddContent(value, "body", MaxBodyCharacters, args, n),
                    "text" => ReadTopic(value, out topic),
                    "state" => ReadStates(value, states),
                    "which" => ReadWhich(value, out scope),
                    "selected" => ReadSelected(value, out on, out selectedWithoutSelection),
                    "view" => AddView(value, args),
                    _ => null,
                };
                if (problem is not null)
                {
                    _refs.RemoveRange(refsBefore, _refs.Count - refsBefore);
                    return problem;
                }
            }

            if (values.ContainsKey("since") || values.ContainsKey("until"))
            {
                if (AddPeriod(values.TryGetValue("since", out var sinceValue) ? sinceValue : null, values.TryGetValue("until", out var untilValue) ? untilValue : null, args, n) is { } problem)
                {
                    _refs.RemoveRange(refsBefore, _refs.Count - refsBefore);
                    return problem;
                }
            }

            // Sending acts on drafts only: the query itself says so, so a bare "send my drafts" never points back or means every mail.
            if (action == AgentAction.SendDrafts && !states.Contains("draft"))
                states.Add("draft");

            if (selectedWithoutSelection && action != AgentAction.SearchMail)
            {
                // "These", "this mail" with nothing selected: what the previous request found on this device, or a request
                // for the whole sentence. Never every mail that matches the other words.
                on = NewRef(n, "them", AssistantRefKinds.Item, AssistantRefBy.Pronoun, null).Id;
            }
            else if (states.Count > 0 || topic is not null)
            {
                var item = NewRef(n, "item", AssistantRefKinds.Item, AssistantRefBy.Description, null, props: new AssistantRefProps(State: states.Count == 0 ? null : states, Topic: topic));
                on ??= item.Id;
            }
            else if (on is null && action != AgentAction.SearchMail && spec.Fields.Contains("from") && !values.Keys.Any(Filters.Contains))
            {
                // A change with nothing to say which mails ("delete them") points back to what the previous request found
                // on this device, or asks for the whole request; it never means every mail.
                on = NewRef(n, "them", AssistantRefKinds.Item, AssistantRefBy.Pronoun, null).Id;
            }

            _steps.Add(new AssistantStep(n, action.ToString(), on, null, scope, false, null, args, Confidence, null, null));
            return null;
        }

        private string? AddAccount(JsonElement value, List<AssistantArg> args, int n)
        {
            if (Bounded(value, MaxFieldCharacters) is not { } name)
                return "wrongType";
            if (!Grounded(name) && !(context.Accounts.Any(a => TextMatch.Same(a, name)) && Overlaps(name)))
                return "ungrounded";

            var by = TextMatch.LooksLikeAddress(name) ? AssistantRefBy.Address : AssistantRefBy.Name;
            if (by == AssistantRefBy.Address && !Verbatim(name, false))
                return "ungrounded";
            args.Add(new AssistantArg("account", NewRef(n, "account", AssistantRefKinds.Account, by, name).Id));
            return null;
        }

        private string? AddFolder(JsonElement value, string slot, List<AssistantArg> args, int n)
        {
            if (Bounded(value, MaxFieldCharacters) is not { } name)
                return "wrongType";

            AssistantRef folder;
            if (WellKnownRole(name) is { } wellKnown)
            {
                if (!wellKnown.Words.Any(SaysPhrase))
                    return "ungrounded";
                folder = NewRef(n, slot, AssistantRefKinds.Container, AssistantRefBy.WellKnown, name, props: new AssistantRefProps(WellKnown: wellKnown.Role, Type: AssistantContainerTypes.Folder));
            }
            else if (Grounded(name) || (context.Folders.Any(f => TextMatch.Same(f, name)) && Overlaps(name)))
                folder = NewRef(n, slot, AssistantRefKinds.Container, AssistantRefBy.Name, name, props: new AssistantRefProps(Type: AssistantContainerTypes.Folder));
            else
                return "ungrounded";

            args.Add(new AssistantArg(slot, folder.Id));
            return null;
        }

        private string? AddSender(JsonElement value, List<AssistantArg> args, int n)
        {
            if (Bounded(value, MaxFieldCharacters) is not { } name)
                return "wrongType";

            var trimmed = name.Trim();
            AssistantRef sender;
            if (TextMatch.LooksLikeAddress(trimmed))
            {
                if (!Verbatim(trimmed, false))
                    return "ungrounded";
                sender = NewRef(n, "from", AssistantRefKinds.Person, AssistantRefBy.Address, trimmed, AssistantRoles.Sender);
            }
            else if (TextMatch.LooksLikeDomain(trimmed.TrimStart('@')))
            {
                var domain = trimmed.TrimStart('@');
                if (!Verbatim(domain, true))
                    return "ungrounded";
                sender = NewRef(n, "from", AssistantRefKinds.Org, AssistantRefBy.Domain, domain, AssistantRoles.Sender, new AssistantRefProps(Domain: domain));
            }
            else
            {
                if (trimmed.Contains('@') || !NamedByUser(trimmed))
                    return "ungrounded";
                sender = NewRef(n, "from", AssistantRefKinds.Person, AssistantRefBy.Name, trimmed, AssistantRoles.Sender);
            }
            args.Add(new AssistantArg("sender", sender.Id));
            return null;
        }

        private string? AddRecipients(JsonElement value, string role, List<AssistantArg> args, int n)
        {
            var entries = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList() : [value];
            if (entries.Count == 0)
                return null;
            if (entries.Count > MaxRecipients)
                return "tooManyRecipients";

            var ids = new List<string>();
            foreach (var entry in entries)
            {
                if (Bounded(entry, MaxFieldCharacters) is not { } raw)
                    return "wrongType";

                var name = raw.Trim();
                // A recipient is someone the user wrote: their address, or their name for the device to find in the
                // contacts. An address the user did not type is never taken from the answer.
                if (TextMatch.LooksLikeAddress(name))
                {
                    if (!Verbatim(name, false))
                        return "recipient";
                    ids.Add(NewRef(n, role, AssistantRefKinds.Person, AssistantRefBy.Address, name, role).Id);
                }
                else
                {
                    if (name.Contains('@') || !NamedByUser(name))
                        return "recipient";
                    ids.Add(NewRef(n, role, AssistantRefKinds.Person, AssistantRefBy.Name, name, role).Id);
                }
            }

            args.Add(new AssistantArg(role, null, ids));
            return null;
        }

        private string? AddContent(JsonElement value, string slot, int max, List<AssistantArg> args, int n)
        {
            if (Bounded(value, max) is not { } text)
                return value.ValueKind == JsonValueKind.String ? "tooLong" : "wrongType";

            var clean = CleanText(text);
            if (clean.Length == 0)
                return null;
            var content = NewRef(n, slot, AssistantRefKinds.Content, AssistantRefBy.Dictated, null,
                content: new AssistantContent(Mode: AssistantRefBy.Dictated, Text: clean));
            args.Add(new AssistantArg(slot, content.Id));
            return null;
        }

        private string? ReadTopic(JsonElement value, out string? topic)
        {
            topic = null;
            if (Bounded(value, MaxFieldCharacters) is not { } text)
                return "wrongType";
            if (!Grounded(text))
                return "ungrounded";
            topic = CleanText(text);
            return null;
        }

        private static string? ReadStates(JsonElement value, List<string> states)
        {
            var entries = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList() : [value];
            foreach (var entry in entries)
            {
                if (entry.ValueKind != JsonValueKind.String || !States.TryGetValue(entry.GetString()!.Trim(), out var state))
                    return "badValue";
                if (!states.Contains(state))
                    states.Add(state);
            }

            return states.Contains("read") && states.Contains("unread") ? "badValue" : null;
        }

        private static string? ReadWhich(JsonElement value, out string? scope)
        {
            scope = null;
            int count;
            if (value.ValueKind == JsonValueKind.Number)
            {
                if (!value.TryGetInt32(out count))
                    return "badValue";
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                var word = value.GetString()!.Trim().ToLowerInvariant();
                switch (word)
                {
                    case "all":
                        return null;
                    case "latest" or "newest" or "last":
                        scope = AssistantScopes.Latest;
                        return null;
                    case "oldest" or "first":
                        scope = AssistantScopes.Oldest;
                        return null;
                }

                if (!int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out count))
                    return "badValue";
            }
            else
            {
                return "wrongType";
            }

            if (count < 1 || count > MaxLatest)
                return "badValue";
            scope = count == 1 ? AssistantScopes.Latest : AssistantScopes.CountPrefix + count.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        private string? ReadSelected(JsonElement value, out string? on, out bool withoutSelection)
        {
            on = null;
            withoutSelection = false;
            var selected = value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
                _ => (bool?)null,
            };
            if (selected is null)
                return "wrongType";
            if (selected == true && context.SelectedMails > 0)
                on = AssistantStep.OnSelection;
            else if (selected == true)
                withoutSelection = true;
            return null;
        }

        private static string? AddView(JsonElement value, List<AssistantArg> args)
        {
            if (value.ValueKind != JsonValueKind.String)
                return "wrongType";
            if (!Views.TryGetValue(value.GetString()!.Trim(), out var view))
                return "badValue";
            args.Add(new AssistantArg("view", Value: view));
            return null;
        }

        private string? AddPeriod(JsonElement? since, JsonElement? until, List<AssistantArg> args, int n)
        {
            var start = since is { } s ? ReadDate(s) : null;
            var end = until is { } u ? ReadDate(u) : null;
            if ((since is not null && start is null) || (until is not null && end is null))
                return "badDate";

            var today = DateOnly.FromDateTime(context.Today);
            if (start is { } a && (a < today.AddYears(-30) || a > today.AddDays(1)))
                return "badDate";
            if (end is { } b && (b < today.AddYears(-30) || b > today.AddYears(1)))
                return "badDate";
            if (start is { } from && end is { } to && to < from)
                return "badDate";

            // Both days included: the range ends at the start of the day after "until" (or after today).
            var exclusiveEnd = (end ?? (start is { } begin && begin > today ? begin : today)).AddDays(1);
            var time = new AssistantTime(Start: start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), End: exclusiveEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), AllDay: true);
            args.Add(new AssistantArg("period", NewRef(n, "period", AssistantRefKinds.Time, AssistantRefBy.Range, null, time: time).Id));
            return null;
        }

        private static DateOnly? ReadDate(JsonElement value)
            => value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString()!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

        private AssistantRef NewRef(int n, string slot, string kind, string by, string? text, string? role = null, AssistantRefProps? props = null, AssistantTime? time = null, AssistantContent? content = null)
        {
            var reference = new AssistantRef($"s{n}-{slot}-{_refs.Count + 1}", kind, by, text, text, role, null, null, props, time, content);
            _refs.Add(reference);
            return reference;
        }

        /// <summary>Every word of <paramref name="value"/> is one the user typed (a plural, an elision or a longer form of it counts).</summary>
        private bool Grounded(string value)
        {
            var words = TextMatch.Words(value);
            return words.Length > 0 && words.All(Typed);
        }

        /// <summary>At least one word of a name the device sent is one the user typed.</summary>
        private bool Overlaps(string value) => TextMatch.Words(value).Any(word => word.Length >= 3 && Typed(word));

        private bool Typed(string word)
            => _requestWords.Contains(word)
               || _requestWords.Any(typed => (typed.Length >= 4 && word.StartsWith(typed, StringComparison.Ordinal)) || (word.Length >= 4 && typed.StartsWith(word, StringComparison.Ordinal)));

        /// <summary>
        /// Every word of a person's name is a word the user typed, as typed: "Paula" or "Pauline" is not "Paul", and a
        /// name the device then looks up in the contacts is never one the model completed.
        /// </summary>
        private bool NamedByUser(string value)
        {
            var words = TextMatch.Words(value);
            return words.Length > 0 && words.All(_requestWords.Contains);
        }

        /// <summary>Whether the request holds these folded words one after the other, as whole words.</summary>
        private bool SaysPhrase(string phrase)
        {
            var wanted = phrase.Split(' ');
            for (var i = 0; i + wanted.Length <= _requestSequence.Length; i++)
            {
                var all = true;
                for (var k = 0; k < wanted.Length && all; k++)
                    all = string.Equals(_requestSequence[i + k], wanted[k], StringComparison.Ordinal);
                if (all)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the user typed this address (or domain) whole: not inside a longer address ("ann@x.io" in
        /// "joann@x.io") or a longer domain ("example.com" in "example.community"). A domain may follow the "@" of an
        /// address the user typed.
        /// </summary>
        private bool Verbatim(string value, bool domain)
        {
            var needle = value.Trim().TrimStart('@');
            if (needle.Length == 0)
                return false;

            var request = context.Request;
            for (var at = request.IndexOf(needle, StringComparison.OrdinalIgnoreCase); at >= 0; at = at + 1 < request.Length ? request.IndexOf(needle, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
            {
                var end = at + needle.Length;
                var startsClean = at == 0 || !IsAddressCharacter(request[at - 1]) || (domain && request[at - 1] == '@');
                // A dot right after the value ends the sentence unless a letter or digit follows it.
                var endsClean = end >= request.Length
                    || !IsAddressCharacter(request[end])
                    || (request[end] == '.' && (end + 1 >= request.Length || !char.IsLetterOrDigit(request[end + 1])));
                if (startsClean && endsClean)
                    return true;
            }

            return false;
        }

        private static bool IsAddressCharacter(char character) => char.IsLetterOrDigit(character) || character is '.' or '_' or '%' or '+' or '-' or '@';

        private static (string Role, string[] Words)? WellKnownRole(string name)
        {
            var key = string.Join(' ', TextMatch.Words(name));
            foreach (var entry in WellKnown)
            {
                if (entry.Words.Contains(key, StringComparer.Ordinal))
                    return entry;
            }

            return null;
        }
    }

    /// <summary>The string value when it is a string of at most <paramref name="max"/> characters.</summary>
    private static string? Bounded(JsonElement value, int max)
        => value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && text.Length <= max && text.Trim().Length > 0 ? text : null;

    private static string CleanText(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            // Format characters (bidirectional overrides and isolates, zero-width marks) can make shown text read
            // differently from what it holds: they go with the other control characters.
            if (character is '\n' or '\t' || (!char.IsControl(character) && CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.Format))
                builder.Append(character);
        }

        return builder.ToString().Trim();
    }

    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        return null;
    }

    private static string? Text(JsonElement element, string name)
        => Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary>
    /// The last JSON value in the text that looks like an answer: an object with commands or outOfScope, an object
    /// with an action, or an array of such objects. Reasoning or an echoed example before it is skipped.
    /// </summary>
    private static JsonElement? FindAnswer(string answer)
    {
        var text = AiTextClient.RemoveReasoning(answer);
        if (text.Length > MaxAnswerCharacters)
            text = text[..AssistantReadingPrompts.SafeCut(text, MaxAnswerCharacters)];

        JsonElement? found = null;
        var index = 0;
        while (index < text.Length)
        {
            var start = text.IndexOfAny(['{', '['], index);
            if (start < 0)
                break;

            var end = FindClosing(text, start);
            if (end > start && TryParse(text.AsSpan(start, end - start + 1)) is { } root && LooksLikeAnswer(root))
            {
                found = root;
                index = end + 1;
            }
            else
            {
                index = start + 1;
            }
        }

        return found;
    }

    private static bool LooksLikeAnswer(JsonElement root) => root.ValueKind switch
    {
        JsonValueKind.Object => Property(root, "commands") is not null || Property(root, "outOfScope") is not null || Property(root, "action") is not null,
        JsonValueKind.Array => root.GetArrayLength() > 0 && root.EnumerateArray().All(static e => e.ValueKind == JsonValueKind.Object && Property(e, "action") is not null),
        _ => false,
    };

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
                    depth--;
                    if (depth == 0)
                        return i;
                    break;
            }
        }

        return -1;
    }
}

using Wino.Agent.Runtime.Brain;
using Wino.Agent.Runtime.Plan;
using Wino.Core.Domain.Entities.Calendar;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Entities.Shared;
using Wino.Mail.Api.Contracts.Assistant;

namespace Wino.Agent.Runtime.Ports;

/// <summary>
/// The seam that reads a request: one call per request the user sends, never repeated by the runtime. The app's
/// implementation sends the request to the AI provider the user chose for the assistant (<c>ProviderReadingClient</c>).
/// Text from an on-device transcriber comes in the same way, as an <see cref="Session.AgentRequest"/> with
/// <see cref="Session.AgentInputKind.Spoken"/>.
/// </summary>
public interface IReadingClient
{
    Task<AssistantReading> ReadAsync(AssistantReadRequest request, CancellationToken ct);

    /// <summary>
    /// The actions this reader can produce; null for the whole catalog. The runtime never turns a step into an action
    /// outside this set (through the catalog's equivalents), and a plan holding one is not offered.
    /// </summary>
    IReadOnlySet<AgentAction>? SupportedActions { get; }
}

/// <summary>
/// The exact mails a step would change, found the way the plan executor finds them. The runtime freezes a changing
/// step's query into these items before the plan is shown, so what the user confirms is what runs: the same mails and
/// the same count, and nothing that arrives in between.
/// </summary>
public interface IAgentMailMatcher
{
    /// <summary>Up to <paramref name="max"/> + 1 mails, so the caller can tell that there are more than it allows.</summary>
    Task<IReadOnlyList<ItemRef>> FindMailsAsync(Guid? accountId, MailQuery query, AgentAction action, int max, CancellationToken ct);

    /// <summary>
    /// How many of these mails a delete removes for good instead of moving them to the trash: the ones already in a
    /// trash folder, and drafts (the app's delete rules).
    /// </summary>
    Task<int> CountDeletedForGoodAsync(IReadOnlyList<ItemRef> items, CancellationToken ct);
}

/// <summary>
/// The line the user reads for a resolved step, written on the device from resolved values (names with
/// <c>**</c> around them, in the app's language). A reader's own gloss is never shown when this port is set.
/// </summary>
public interface IAgentPlanWording
{
    /// <param name="step">The step as resolved, with the query it was found by.</param>
    /// <param name="items">The exact items the step was frozen to, when it was (see <see cref="IAgentMailMatcher"/>).</param>
    Task<string> DescribeAsync(ResolvedStep step, IReadOnlyList<ItemRef>? items, Resolve.DomainIndex index, CancellationToken ct);
}

/// <summary>
/// Read-only questions the runtime asks the device. Everything returned stays on the device; the runtime puts ids,
/// addresses and display names into plans and the brain, never content. Lists are the account's current state;
/// the runtime snapshots them once per turn.
/// </summary>
public interface IAgentDomainQueries
{
    /// <summary>Every account in the user's order.</summary>
    Task<IReadOnlyList<MailAccount>> GetAccountsAsync(CancellationToken ct);

    Task<IReadOnlyList<MailAccountAlias>> GetAliasesAsync(Guid accountId, CancellationToken ct);

    Task<IReadOnlyList<MailItemFolder>> GetFoldersAsync(Guid accountId, CancellationToken ct);

    Task<IReadOnlyList<AccountCalendar>> GetCalendarsAsync(Guid accountId, CancellationToken ct);

    Task<IReadOnlyList<AccountTaskList>> GetTaskListsAsync(Guid accountId, CancellationToken ct);

    Task<IReadOnlyList<MailCategory>> GetCategoriesAsync(Guid accountId, CancellationToken ct);

    Task<IReadOnlyList<ContactList>> GetContactListsAsync(CancellationToken ct);

    /// <summary>
    /// Contacts whose display name words or address local part start with any word of <paramref name="query"/>
    /// (case and accents ignored), top correspondents first, at most <paramref name="limit"/>. An empty query
    /// returns the top correspondents. The runtime ranks them itself.
    /// </summary>
    Task<IReadOnlyList<AgentContact>> SearchContactsAsync(string query, int limit, CancellationToken ct);

    /// <summary>Senders (from received mail) whose name, address or domain contains <paramref name="query"/>, most frequent first.</summary>
    Task<IReadOnlyList<AgentSender>> SearchSendersAsync(string query, int limit, CancellationToken ct);

    Task<int> CountMailsAsync(Guid? accountId, MailQuery query, CancellationToken ct);

    Task<IReadOnlyList<AgentEventSummary>> FindEventsAsync(Guid? accountId, EventQuery query, int limit, CancellationToken ct);

    Task<IReadOnlyList<AgentTaskSummary>> FindTasksAsync(Guid? accountId, TaskQuery query, int limit, CancellationToken ct);

    /// <summary>Busy intervals of the account's calendars (all accounts when null) for free-slot search.</summary>
    Task<IReadOnlyList<AgentBusyInterval>> GetBusyIntervalsAsync(Guid? accountId, DateTime from, DateTime to, CancellationToken ct);
}

/// <summary><see cref="IsTopCorrespondent"/>: the user mails this address often (the device's own measure).</summary>
public sealed record AgentContact(Guid? ContactId, string Address, string? Name, bool IsTopCorrespondent, Guid? AccountId = null);

public sealed record AgentSender(string Address, string? Name, string Domain, int Count);

public sealed record AgentEventSummary(Guid Id, Guid AccountId, Guid CalendarId, string Title, DateTime Start, DateTime End, bool AllDay, bool IsOrganizer, int AttendeeCount, bool Recurring);

public sealed record AgentTaskSummary(Guid Id, Guid AccountId, Guid ListId, string Title, DateTime? Due, bool Completed, bool Important);

public sealed record AgentBusyInterval(DateTime Start, DateTime End);

/// <summary>"Remember this?" after a plan ran. True saves the proposal, false declines it for 30 days.</summary>
public interface IAgentPrompter
{
    Task<bool> ProposeAsync(BrainProposal proposal, CancellationToken ct);
}

/// <summary>
/// Storage for the brain document: an opaque byte array the app keeps encrypted at rest with a device key. The
/// runtime owns the format; the app owns the bytes.
/// </summary>
public interface IAgentBrainStorage
{
    Task<byte[]?> ReadAsync(CancellationToken ct);

    Task WriteAsync(byte[] document, CancellationToken ct);

    Task DeleteAsync(CancellationToken ct);
}

/// <summary>The device's clock and the user's time preferences, read at each request.</summary>
public interface IAgentClock
{
    DateTime LocalNow { get; }

    string TimeZoneId { get; }

    DayOfWeek WeekStart { get; }

    TimeOnly? WorkDayStart { get; }

    TimeOnly? WorkDayEnd { get; }

    string? UiCulture { get; }

    IReadOnlyList<string> ExpectedLanguages { get; }
}

/// <summary>Runs a resolved plan in step order, chaining <see cref="StepTarget.FromStep"/> targets from earlier outcomes; reports light outcomes only.</summary>
public interface IAgentPlanExecutor
{
    Task<PlanOutcome> ExecuteAsync(ResolvedPlan plan, IProgress<StepOutcome> progress, CancellationToken ct);
}

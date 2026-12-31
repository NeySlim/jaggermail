#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Wino.Core.Domain.Models.Accounts;

namespace Wino.Services;

/// <summary>
/// The plaintext of a backup. Every section is optional so older and newer builds can read
/// each other's documents; a missing section means "not exported". Local ids never travel:
/// per-account items name their account by address and provider, and everything else by name.
/// </summary>
internal sealed class BackupDocument
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public DateTime ExportedAtUtc { get; set; }
    public string? PreferencesJson { get; set; }
    public List<SnapshotMailbox>? Mailboxes { get; set; }
    public List<SnapshotTemplate>? Templates { get; set; }
    public List<SnapshotShortcut>? Shortcuts { get; set; }
    public List<SnapshotRemoteContentRule>? RemoteContentRules { get; set; }
    public List<SnapshotFilter>? Filters { get; set; }
    public List<SnapshotCategory>? Categories { get; set; }
    public List<SnapshotAlias>? Aliases { get; set; }
    public List<SnapshotMergedInbox>? MergedInboxes { get; set; }

    /// <summary>
    /// Which modes each mailbox had turned on. A missing section restores with contacts and To Do off.
    /// </summary>
    public List<SnapshotAccountCapabilities>? AccountCapabilities { get; set; }
    public BackupAppearance? Appearance { get; set; }

    /// <summary>
    /// The real authentication methods and OAuth registration of mailboxes that sign in with OAuth2.
    /// <see cref="Mailboxes"/> carries <c>Auto</c> for them, because older builds fall back to PLAIN for IMAP and
    /// throw for SMTP on a method they do not know. Never holds tokens.
    /// </summary>
    public List<SnapshotOAuthProfile>? OAuthProfiles { get; set; }
}

/// <summary>A mailbox and its settings. Never holds a password or a token.</summary>
internal sealed class SnapshotMailbox
{
    public string Address { get; set; } = string.Empty;
    public int ProviderType { get; set; }
    public int SpecialImapProvider { get; set; }
    public string? AccountName { get; set; }
    public string? SenderName { get; set; }
    public string? AccountColorHex { get; set; }
    public int SortOrder { get; set; }
    public bool IsCalendarAccessGranted { get; set; }
    public int CalendarSupportMode { get; set; }
    public string? IncomingServer { get; set; }
    public string? IncomingServerPort { get; set; }
    public string? IncomingServerUsername { get; set; }
    public int? IncomingServerSocketOption { get; set; }
    public int? IncomingAuthenticationMethod { get; set; }
    public string? OutgoingServer { get; set; }
    public string? OutgoingServerPort { get; set; }
    public string? OutgoingServerUsername { get; set; }
    public int? OutgoingServerSocketOption { get; set; }
    public int? OutgoingAuthenticationMethod { get; set; }
    public string? CalDavServiceUrl { get; set; }
    public string? CalDavUsername { get; set; }
    public string? ProxyServer { get; set; }
    public string? ProxyServerPort { get; set; }
    public int? MaxConcurrentClients { get; set; }
    public bool? IsMailAccessGranted { get; set; }
    public bool? ShouldAppendMessagesToSentFolder { get; set; }
    public bool? IsNotificationsEnabled { get; set; }
    public bool? IsFocusedInboxEnabled { get; set; }
    public bool? IsSignatureEnabled { get; set; }
    public bool? IsTaskbarBadgeEnabled { get; set; }
    public bool? IsJumpListEnabled { get; set; }
    public Guid? SignatureIdForNewMessages { get; set; }
    public Guid? SignatureIdForFollowingMessages { get; set; }
    public List<SnapshotSignature>? Signatures { get; set; }
    public List<SnapshotFolder>? Folders { get; set; }
}

internal sealed class SnapshotSignature
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string HtmlBody { get; set; } = string.Empty;
}

internal sealed class SnapshotFolder
{
    public string RemoteFolderId { get; set; } = string.Empty;
    public bool IsSticky { get; set; }
    public bool IsHidden { get; set; }
    public int Order { get; set; }
    public bool ShowUnreadCount { get; set; }
    public bool IsJumpListEnabled { get; set; }

    /// <summary>Null in snapshots written before the column existed; such an import leaves the folder following its account.</summary>
    public bool? NotifyOnNewMail { get; set; }
}

internal sealed class SnapshotTemplate
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HtmlContent { get; set; } = string.Empty;

    /// <summary>Null in snapshots written before templates had a subject; such an import keeps the local subject.</summary>
    public string? Subject { get; set; }
}

internal sealed class SnapshotShortcut
{
    public int Mode { get; set; }
    public string Key { get; set; } = string.Empty;
    public int ModifierKeys { get; set; }
    public int Action { get; set; }
    public bool IsEnabled { get; set; }
}

/// <summary>
/// A remote content sender rule. Rules match by pattern on import.
/// </summary>
internal sealed class SnapshotRemoteContentRule
{
    public string Pattern { get; set; } = string.Empty;
    public int Policy { get; set; }
    public int Source { get; set; }
    public DateTime CreatedUtc { get; set; }
}

internal sealed class SnapshotFilter
{
    public string AccountAddress { get; set; } = string.Empty;
    public int ProviderType { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SourceRemoteFolderId { get; set; } = string.Empty;
    public int MatchMode { get; set; }
    public bool IsEnabled { get; set; }
    public int Sequence { get; set; }
    public bool StopProcessing { get; set; }
    public List<SnapshotFilterCondition> Conditions { get; set; } = [];
    public List<SnapshotFilterAction> Actions { get; set; } = [];
}

internal sealed class SnapshotFilterCondition
{
    public int Order { get; set; }
    public int Field { get; set; }
    public int Operator { get; set; }
    public string Value { get; set; } = string.Empty;
}

internal sealed class SnapshotFilterAction
{
    public int Order { get; set; }
    public int Type { get; set; }
    public string? TargetRemoteFolderId { get; set; }
}

internal sealed class SnapshotCategory
{
    public string AccountAddress { get; set; } = string.Empty;
    public int ProviderType { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public string? BackgroundColorHex { get; set; }
    public string? TextColorHex { get; set; }
    public int Source { get; set; }
}

internal sealed class SnapshotAlias
{
    public string AccountAddress { get; set; } = string.Empty;
    public int ProviderType { get; set; }
    public string AliasAddress { get; set; } = string.Empty;
    public string? ReplyToAddress { get; set; }
    public string? AliasSenderName { get; set; }
}

internal sealed class SnapshotMergedInbox
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Missing in snapshots from builds before account groups, whose groups were all combined.</summary>
    public bool? CombineFolders { get; set; }

    public string? ColorKey { get; set; }

    /// <summary>The stored <see cref="Wino.Core.Domain.Enums.AccountGroupIcon"/> value.</summary>
    public int? Icon { get; set; }

    public List<SnapshotMailboxReference> Members { get; set; } = [];
}

internal sealed class SnapshotAccountCapabilities
{
    public string AccountAddress { get; set; } = string.Empty;
    public int ProviderType { get; set; }
    public bool IsCalendarEnabled { get; set; }
    public int CalendarIntegrationSource { get; set; }
    public bool IsContactsEnabled { get; set; }
    public int ContactIntegrationSource { get; set; }

    /// <summary>
    /// CardDAV endpoint of a custom mailbox. The server mailbox contract only carries the CalDAV one.
    /// </summary>
    public string? CardDavServiceUrl { get; set; }
    public bool IsTasksEnabled { get; set; }
    public int TaskIntegrationSource { get; set; }

    /// <summary>
    /// The Entra app an Outlook mailbox signs in with. Absent for the legacy app, so restored accounts stay on their client.
    /// </summary>
    public string? OutlookClientId { get; set; }
}

internal sealed class SnapshotOAuthProfile
{
    public string AccountAddress { get; set; } = string.Empty;
    public int ProviderType { get; set; }
    public int IncomingAuthenticationMethod { get; set; }
    public int OutgoingAuthenticationMethod { get; set; }
    public SnapshotOAuthClientProfile? Profile { get; set; }
}

internal sealed class SnapshotOAuthClientProfile
{
    public string Issuer { get; set; } = string.Empty;
    public string? AuthorizationEndpoint { get; set; }
    public string? TokenEndpoint { get; set; }
    public string? RevocationEndpoint { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string Scopes { get; set; } = string.Empty;
    public string? Resource { get; set; }
    public int RedirectKind { get; set; }
    public int? LoopbackPort { get; set; }
    public int TrustSource { get; set; }
    public int SaslMechanism { get; set; }
}

internal sealed class SnapshotMailboxReference
{
    public string AccountAddress { get; set; } = string.Empty;
    public int ProviderType { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BackupDocument))]
[JsonSerializable(typeof(List<SnapshotOAuthProfile>))]
internal sealed partial class BackupJsonContext : JsonSerializerContext;

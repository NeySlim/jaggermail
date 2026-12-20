namespace Wino.Core.Domain.Enums;

/// <summary>What delivers live mail updates for one account, besides the timer.</summary>
public enum LiveCoverageKind
{
    None,

    /// <summary>IMAP account with a listening IDLE connection.</summary>
    ImapIdle,

    /// <summary>On-premises Exchange account with an open MAPI notification session or EWS streaming subscription.</summary>
    ExchangeNotifications
}

/// <summary>The state of a desktop IMAP account's IDLE loop.</summary>
public enum ImapIdleState
{
    /// <summary>No loop runs; <c>Reason</c> on the status says why it ended.</summary>
    Stopped,

    /// <summary>The inbox is being watched; changes arrive without the timer.</summary>
    Listening,

    /// <summary>The connection dropped and the loop is waiting to reconnect.</summary>
    Reconnecting
}

/// <summary>The state of a desktop Exchange account's change listener (MAPI notifications or EWS streaming).</summary>
public enum ExchangeNotificationState
{
    /// <summary>No listener runs; <c>Reason</c> on the status says why it ended.</summary>
    Stopped,

    /// <summary>The mailbox is subscribed; changes arrive without the timer.</summary>
    Listening,

    /// <summary>The session or subscription dropped and the listener is waiting to reconnect.</summary>
    Reconnecting
}

namespace Wino.Core.Domain.Models.Folders;

/// <summary>
/// What a folder's context menu offers about new-mail notifications. A null state omits the entries:
/// the account's notification switch or its shared-mailbox switch already decides, or the folder
/// spans accounts and has no single choice.
/// </summary>
/// <param name="WillNotify">Whether the folder notifies now, by its own choice or by the account's scope.</param>
/// <param name="DiffersFromAccount">Whether the folder's own choice differs from the account's scope, so the menu can offer following it again.</param>
public sealed record FolderNotificationMenuState(bool WillNotify, bool DiffersFromAccount);
using System.Threading.Tasks;

namespace Wino.Core.Domain.Models.Accounts;

/// <summary>
/// Asks the user for the passphrase of a backup. <see cref="IsNewBackup"/> is set when the
/// user chooses a passphrase for a new backup, which the prompt should have them confirm.
/// <see cref="WasRejected"/> is set when a previous answer did not open the backup.
/// </summary>
public sealed record BackupPassphraseRequest(bool WasRejected, bool IsNewBackup = false);

/// <summary>
/// Supplies the passphrase for a backup. Returns null when the user cancels.
/// </summary>
public delegate Task<string?> BackupPassphrasePrompt(BackupPassphraseRequest request);

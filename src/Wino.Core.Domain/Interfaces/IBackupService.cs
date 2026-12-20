#nullable enable
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Accounts;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Moves the app's preferences, accounts and user-authored data between installs as one encrypted backup file,
/// encrypted on this device with a passphrase.
/// </summary>
public interface IBackupService
{
    /// <summary>Encrypts the selected data for a file.</summary>
    Task<BackupFileExportResult> ExportToFileAsync(BackupSelection selection, BackupPassphrasePrompt passphrasePrompt, CancellationToken cancellationToken = default);

    /// <summary>Applies an encrypted backup file. Plain JSON exports are rejected.</summary>
    Task<BackupImportResult> ImportFromFileAsync(byte[] content, BackupPassphrasePrompt passphrasePrompt, CancellationToken cancellationToken = default);
}

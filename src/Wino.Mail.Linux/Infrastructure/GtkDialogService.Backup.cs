using Wino.Core.Domain.Models.Accounts;
using Wino.Mail.Linux.Views.Dialogs;

namespace Wino.Mail.Linux.Infrastructure;

internal sealed partial class GtkDialogService
{
    public Task<string?> ShowBackupPassphraseDialogAsync(BackupPassphraseRequest request)
        => PresentAsync<string?>(owner => BackupPassphraseDialog.PresentAsync(owner, request), null);
}

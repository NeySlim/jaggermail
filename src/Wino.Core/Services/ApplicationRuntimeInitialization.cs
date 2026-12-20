using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Interfaces;
using Wino.Services;

namespace Wino.Core.Services;

/// <summary>Checkpoints completed startup steps so retry does not repeat subscriptions.</summary>
public sealed class ApplicationRuntimeInitialization(
    Func<IDatabaseService> database,
    Func<IMailIntelligenceStore> intelligenceStore,
    Func<ITranslationService> translations,
    Func<IKeyboardShortcutService> shortcuts,
    Func<AccountProfilePictureMaintenance> pictures,
    Func<AccountSenderPictureDirectory> senderPictures,
    Func<IMailIntelligenceCoordinator> intelligence,
    Func<ISyncCoordinator>? syncCoordinator = null,
    Func<IEnumerable<IStartupInitializer>>? startupInitializers = null,
    Func<ICredentialStoreMigrationService?>? credentialMigration = null,
    Func<ScheduledSendDispatcher>? scheduledSends = null,
    Func<IMailFollowUpService>? followUps = null)
{
    private int _completedStep;
    private bool _startupInitializersCompleted;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await RunStartupInitializersAsync(cancellationToken);
        await StepAsync(1, () => translations().InitializeAsync(), cancellationToken);
        await StepAsync(2, () => Task.WhenAll(database().InitializeAsync(), intelligenceStore().InitializeAsync(),
            translations().InitializeAsync()), cancellationToken);

        // Moves credentials an earlier release kept in plaintext into the secure store before any synchronizer reads them.
        if (credentialMigration?.Invoke() is { } migration)
            await StepAsync(3, () => migration.MigrateAsync(cancellationToken), cancellationToken);

        // The initial per-account live coverage, once the database is ready and before the first timer tick reads it.
        if (syncCoordinator is not null)
            await StepAsync(4, () => syncCoordinator().InitializeAsync(cancellationToken), cancellationToken);

        await StepAsync(5, () => shortcuts().InitializeAsync(), cancellationToken);
        await StepAsync(6, () => pictures().MigrateLegacyAsync(), cancellationToken);
        await StepAsync(7, () => senderPictures().InitializeAsync(), cancellationToken);
        // This method installs several subscriptions before returning. If it throws part
        // way through, the singleton cannot safely be retried without its own rollback.
        await StepAsync(8, async () =>
        {
            var coordinator = intelligence();
            try
            {
                await coordinator.InitializeAsync();
            }
            catch (Exception ex)
            {
                // A partial subscription failure is terminal. Dispose only this failed
                // process service, never a service still used by another shell window.
                if (coordinator is IAsyncDisposable disposable)
                {
                    try { await disposable.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
                    catch (Exception) { }
                }
                throw new RuntimeInitializationFaultException(ex);
            }
        }, cancellationToken);
    }

    public Task RunBackgroundStartupAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.WhenAll(pictures().BackfillAsync(), StartScheduledSendsAsync(),
            StartFollowUpsAsync());
    }

    private async Task StartScheduledSendsAsync()
    {
        if (scheduledSends is null)
            return;

        try
        {
            await scheduledSends().StartAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Scheduled sends could not start.");
        }
    }

    private async Task StartFollowUpsAsync()
    {
        if (followUps is null)
            return;

        try
        {
            var service = followUps();
            await service.InitializeAsync();
            await service.RemoveOrphansAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Follow-up reminders could not start.");
        }
    }

    /// <summary>Runs first so shared configuration is in place even when a later step such as the database fails.</summary>
    private async Task RunStartupInitializersAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_startupInitializersCompleted || startupInitializers is null)
            return;

        foreach (var initializer in startupInitializers())
            await initializer.InitializeAsync();

        _startupInitializersCompleted = true;
    }

    private async Task StepAsync(int step, Func<Task> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_completedStep >= step)
            return;

        await operation();
        _completedStep = step;
        cancellationToken.ThrowIfCancellationRequested();
    }
}

public sealed class RuntimeInitializationFaultException(Exception innerException)
    : Exception("Runtime startup failed during a service subscription step; restart the process before retrying.", innerException);

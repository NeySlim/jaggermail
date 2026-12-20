#if DEBUG
using Microsoft.Extensions.DependencyInjection;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.SemanticIndexing;
using Wino.Mail.Linux.Views.Settings;
using Wino.Mail.Linux.Views.Settings.Intelligence;
using Wino.Mail.ViewModels.Activation;

namespace Wino.Mail.Linux.Infrastructure.Diagnostics;

/// <summary>
/// <c>debug-intelligence</c> (<c>as</c>), the Linux twin of the macOS intel bridge commands:
/// <c>['open', 'home'|'classification'|'manage'|'coverage-fake'|'chatgpt']</c> opens a page in Settings (manage: first account;
/// coverage-fake: the editor over sample folders and a two-year inventory; chatgpt: the stored ChatGPT provider, or a new one);
/// <c>['coverage-select'|'coverage-preset', i]</c>,
/// <c>['coverage-range', start, end]</c>, <c>['coverage-mode', i]</c>, <c>['coverage-shot', png]</c> (the editor card), <c>['coverage-editor-only', 'on'|'off']</c>;
/// on the open hub, <c>['sorting', 'provider'|'limit', i]</c> picks the i-th sorting provider or ceiling and <c>['sorting', 'agree'|'withdraw'|'resume']</c>
/// presses that button; <c>['sorting-state', path]</c> writes the sorting service's state (no page needed); <c>['state', path]</c> writes the open page's state.
/// Wino Assistant: <c>['open', 'assistant'|'brain']</c>; on the open hub <c>['assistant', 'provider', i]</c> picks the i-th assistant provider and
/// <c>['assistant', 'agree'|'withdraw']</c> presses that button; on the assistant page <c>['assistant', 'open-provider']</c> presses the provider link;
/// <c>['assistant-state', path]</c> writes the assistant provider's state and whether the feature is available (no page needed).
/// </summary>
internal static class IntelligenceDebugActions
{
    public static void Register(Adw.Application application, Func<IServiceProvider?> services)
    {
        var action = Gio.SimpleAction.New("debug-intelligence", GLib.VariantType.New("as"));
        action.OnActivate += (sender, args) =>
        {
            var parts = args.Parameter?.GetStrv(out _) ?? [];
            Observe(RunAsync(services, parts));
        };
        application.AddAction(action);
    }

    private static async Task RunAsync(Func<IServiceProvider?> services, string[] parts)
    {
        var provider = services() ?? throw new InvalidOperationException("The app has not started.");
        var dispatcher = provider.GetRequiredService<IDispatcher>();
        var presenter = provider.GetRequiredService<SettingsWindowPresenter>();
        var shell = provider.GetRequiredService<IApplicationShellHost>();
        var op = parts.Length > 0 ? parts[0] : string.Empty;
        var value = parts.Length > 1 ? parts[1] : string.Empty;
        switch (op)
        {
            case "open":
                switch (value)
                {
                    case "home": await shell.ShowSettingsAsync(WinoPage.WinoIntelligencePage, null); break;
                    case "classification": await shell.ShowSettingsAsync(WinoPage.MailClassificationPage, null); break;
                    case "assistant": await shell.ShowSettingsAsync(WinoPage.VoiceControlSettingsPage, null); break;
                    case "brain": await shell.ShowSettingsAsync(WinoPage.VoiceBrainPage, null); break;
                    case "manage":
                    {
                        var accounts = await provider.GetRequiredService<IAccountService>().GetAccountsAsync();
                        // Without accounts the page opens on an unknown id and shows its load error state.
                        await shell.ShowSettingsAsync(WinoPage.WinoIntelligenceManagementPage, accounts.Count == 0 ? Guid.NewGuid() : accounts[0].Id);
                        break;
                    }
                    case "coverage-fake": await shell.ShowSettingsAsync(WinoPage.IntelligenceCoveragePage, FakeCoverage()); break;
                    case "chatgpt":
                    {
                        // The hub's rule: one ChatGPT account per device, so a stored ChatGPT provider opens instead of a new page.
                        var stored = provider.GetRequiredService<IAiProviderService>().Providers.FirstOrDefault(static p => p.Kind == AiProviderKind.ChatGpt);
                        await shell.ShowSettingsAsync(WinoPage.AiProviderPage, stored is null ? AiProviderKind.ChatGpt : stored.Id);
                        break;
                    }
                    default: throw new ArgumentException($"Unknown page '{value}'.");
                }
                break;
            case "coverage-select" when int.TryParse(value, out var index):
                await dispatcher.ExecuteOnUIThread(() => IntelligenceCoveragePage.Current?.DebugSelect(index));
                break;
            case "coverage-preset" when int.TryParse(value, out var index):
                await dispatcher.ExecuteOnUIThread(() => IntelligenceCoveragePage.Current?.DebugPreset(index));
                break;
            case "coverage-shot" when value.Length > 0:
                await dispatcher.ExecuteOnUIThread(() => IntelligenceCoveragePage.Current?.DebugCapture(value));
                break;
            case "coverage-editor-only":
                await dispatcher.ExecuteOnUIThread(() => IntelligenceCoveragePage.Current?.DebugEditorOnly(value == "on"));
                break;
            case "coverage-mode" when int.TryParse(value, out var index):
                await dispatcher.ExecuteOnUIThread(() =>
                {
                    if (IntelligenceCoveragePage.Current is { } page) page.ViewModel.CoverageModeIndex = index;
                });
                break;
            case "coverage-range" when parts.Length > 2 && int.TryParse(value, out var start) && int.TryParse(parts[2], out var end):
                await dispatcher.ExecuteOnUIThread(() => IntelligenceCoveragePage.Current?.DebugSetRange(start, end));
                break;
            case "sorting" when value.Length > 0:
            {
                var index = parts.Length > 2 && int.TryParse(parts[2], out var parsed) ? parsed : -1;
                await dispatcher.ExecuteOnUIThread(() =>
                {
                    if (presenter.CurrentView is not WinoIntelligencePage page) throw new InvalidOperationException("The Wino Intelligence page is not open.");
                    page.DebugSorting(value, index);
                });
                break;
            }
            case "assistant" when value.Length > 0:
            {
                var index = parts.Length > 2 && int.TryParse(parts[2], out var parsed) ? parsed : -1;
                await dispatcher.ExecuteOnUIThread(() =>
                {
                    switch (presenter.CurrentView)
                    {
                        case WinoIntelligencePage page: page.DebugAssistant(value, index); break;
                        case VoiceControlSettingsPage page when value == "open-provider": page.DebugOpenProvider(); break;
                        default: throw new InvalidOperationException("Neither the Wino Intelligence page nor the Wino Assistant page is open.");
                    }
                });
                break;
            }
            case "assistant-state" when value.Length > 0:
            {
                var state = provider.GetRequiredService<IAssistantProviderService>().State;
                var access = provider.GetRequiredService<IIntelligenceAccessService>().IsAvailable(IntelligenceFeatures.Assistant);
                await File.WriteAllTextAsync(value, $"status={state.Status} provider='{state.ProviderName}' kind={state.ProviderKind} address='{state.ProviderAddress}' "
                    + $"agreed={state.AgreedUtc:O} ready={state.IsReady} needsAgreement={state.NeedsAgreement} feature={access} text='{state.StatusText}'" + Environment.NewLine);
                break;
            }
            case "sorting-state" when value.Length > 0:
            {
                var state = provider.GetRequiredService<IMailSortingService>().State;
                await File.WriteAllTextAsync(value, $"status={state.Status} provider='{state.ProviderName}' kind={state.ProviderKind} address='{state.ProviderAddress}' "
                    + $"agreed={state.AgreedUtc:O} limit={state.MonthlyLimit?.ToString() ?? "none"} sent={state.SentThisMonth} remaining={state.RemainingThisMonth?.ToString() ?? "none"} "
                    + $"pause={state.PauseReason} next={state.NextAttemptUtc:O} waitingSince={state.WaitingSinceUtc:O} classification={state.IsClassificationAvailable} "
                    + $"running={state.IsAutomaticSortingRunning} canResume={state.CanResume} resumesByItself={state.ResumesByItself} needsAgreement={state.NeedsAgreement} "
                    + $"text='{state.StatusText}'" + Environment.NewLine);
                break;
            }
            case "state" when value.Length > 0:
            {
                var text = string.Empty;
                await dispatcher.ExecuteOnUIThread(() => text = presenter.CurrentView switch
                {
                    WinoIntelligencePage page => "home " + page.Describe(),
                    AiProviderPage page => "provider " + page.Describe(),
                    MailClassificationPage page => "classification " + page.Describe(),
                    WinoIntelligenceManagementPage page => "manage " + page.Describe(),
                    IntelligenceCoveragePage page => "coverage " + page.Describe(),
                    VoiceControlSettingsPage page => "assistant " + page.Describe(),
                    _ => $"page={presenter.CurrentPage?.ToString() ?? "-"}"
                });
                await File.WriteAllTextAsync(value, text + Environment.NewLine);
                break;
            }
            default:
                throw new ArgumentException($"Unknown debug-intelligence operation '{op}'.");
        }
        Serilog.Log.Information("Debug action: intelligence {Operation} {Value}.", op, value);
    }

    /// <summary>Sample folders and a two-year inventory for the coverage editor (macOS FakeCoverage).</summary>
    private static IntelligenceCoverageEditorArgs FakeCoverage()
    {
        var account = Guid.NewGuid();
        MailItemFolder Folder(string id, string name, SpecialFolderType type = SpecialFolderType.Other, string? parent = null)
            => new() { Id = Guid.NewGuid(), RemoteFolderId = id, FolderName = name, SpecialFolderType = type, ParentRemoteFolderId = parent ?? string.Empty, IsSynchronizationEnabled = true, MailAccountId = account };
        var folders = new List<MailItemFolder>
        {
            Folder("inbox", "Inbox", SpecialFolderType.Inbox), Folder("archive", "Archive", SpecialFolderType.Archive), Folder("sent", "Sent Items", SpecialFolderType.Sent),
            Folder("projects", "Projects"), Folder("linux", "Linux release", parent: "projects"), Folder("team", "Wino Team", parent: "projects")
        };
        var counts = new Dictionary<string, int> { ["inbox"] = 6210, ["archive"] = 3944, ["sent"] = 1102, ["projects"] = 0, ["linux"] = 212, ["team"] = 328 };
        var rows = new List<IntelligenceCoverageInventoryRow>();
        var now = DateTimeOffset.UtcNow;
        foreach (var (folder, count) in counts)
            for (var i = 0; i < count; i++)
                rows.Add(new IntelligenceCoverageInventoryRow($"{folder}-{i}", now.AddHours(-i * (17520.0 / Math.Max(1, count)) * (1 + 0.6 * Math.Sin(i * 0.01))), folder));
        var inventory = IntelligenceCoverageInventory.Create(account, rows);
        var indexed = Enumerable.Range(0, 1180).Select(i => $"inbox-{i}").ToHashSet(StringComparer.Ordinal);
        var rules = new[]
        {
            SemanticIndexFolderCoverageRule.Latest("inbox", 2500),
            SemanticIndexFolderCoverageRule.DateRange("archive", SemanticIndexRangePreset.SixMonths, null, null),
            SemanticIndexFolderCoverageRule.Latest("linux", 212)
        };
        return new IntelligenceCoverageEditorArgs(account, folders, inventory, indexed, new HashSet<string>(["inbox", "archive", "linux"], StringComparer.Ordinal), rules, SemanticIndexFolderCoverageRule.Latest(string.Empty, 1000));
    }

    private static async void Observe(Task task)
    {
        try { await task; }
        catch (Exception exception) { Serilog.Log.Error(exception, "Debug action debug-intelligence failed."); }
    }
}
#endif

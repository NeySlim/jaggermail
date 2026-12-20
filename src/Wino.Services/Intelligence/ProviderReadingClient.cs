#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Wino.Agent.Runtime.Plan;
using Wino.Agent.Runtime.Ports;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Mail.Api.Contracts.Assistant;

namespace Wino.Services.Intelligence;

/// <summary>
/// Reads an assistant request through the AI provider the user chose for the assistant and agreed to: one request to
/// the provider per request the user sends, never resent (no retry, not even for a dropped connection), cancellable.
/// It sends the typed words, the names of the accounts and mail folders, the day, the app's language and how many mails
/// are selected; never a mail, a contact, an address or what the assistant remembers. The answer becomes a reading the
/// runtime resolves on the device; nothing the device finds goes back to the model. Logs hold counts, durations and
/// fixed categories only, never the request, a name or the answer.
/// </summary>
public sealed class ProviderReadingClient(AssistantProviderService assistant, AiProviderService providers, IAgentDomainQueries queries) : IReadingClient
{
    private const int MaxOutputTokens = 4_096;

    private readonly ILogger _logger = Log.ForContext<ProviderReadingClient>();

    public IReadOnlySet<AgentAction>? SupportedActions => AssistantReadingAnswers.Supported;

    public async Task<AssistantReading> ReadAsync(AssistantReadRequest request, CancellationToken ct)
    {
        if (assistant.ReadyProvider is not { } provider)
            throw new AssistantRequestException(AssistantFailure.NotConfigured);

        var text = request.Text?.Trim() ?? string.Empty;
        var language = Language(request.Locale?.Ui);
        if (text.Length == 0)
            return new AssistantReading(AssistantReading.CurrentVersion, AssistantReadingKinds.Command, language, new AssistantRefusal(AssistantRefusalReasons.NotUnderstood, null), [], [], [], null, 0);
        if (text.Length > AssistantReadingPrompts.MaxRequestCharacters)
            throw new AssistantRequestException(AssistantFailure.RequestTooLong, provider.Name);

        var (accounts, folders) = await NamesAsync(ct).ConfigureAwait(false);
        var today = request.Clock.LocalNow.Date;
        var selected = request.Selection is { Kind: AssistantSelectionKind.Mail } selection ? Math.Max(1, selection.Count) : 0;
        var user = AssistantReadingPrompts.User(text, today, request.Locale?.Ui, request.Clock.WeekStart, selected, accounts, folders);

        AiTextClient client;
        try
        {
            client = await providers.CreateClientAsync(provider.Id, ct).ConfigureAwait(false);
        }
        catch (IntelligenceNotConfiguredException)
        {
            throw new AssistantRequestException(AssistantFailure.NotConfigured, provider.Name);
        }
        catch (AiProviderException exception)
        {
            throw new AssistantRequestException(AssistantFailure.Provider, provider.Name, exception);
        }

        using (client)
        {
            var stopwatch = Stopwatch.StartNew();
            string answer;
            try
            {
                answer = await client.CompleteAsync("assistant", AssistantReadingPrompts.System(), user, AiTextEffort.Low,
                    Math.Min(client.Budget.MaxOutputTokens, MaxOutputTokens), ct, retryTransient: false).ConfigureAwait(false);
            }
            catch (AiProviderException exception)
            {
                throw new AssistantRequestException(AssistantFailure.Provider, provider.Name, exception);
            }

            var context = new AssistantReadingAnswers.Context(text, today, language, selected, accounts, folders);
            var (reading, outcome) = AssistantReadingAnswers.Read(answer, context);
            _logger.Information("Assistant request read by a {Kind} provider in {Duration} ms: {Outcome}, {Steps} step(s), {Accounts} account and {Folders} folder name(s) sent",
                provider.Kind, stopwatch.ElapsedMilliseconds, outcome, reading?.Steps.Count ?? 0, accounts.Count, folders.Count);

            return reading ?? throw new AssistantRequestException(AssistantFailure.AnswerUnreadable, provider.Name);
        }
    }

    /// <summary>The account names and the names of the user's own mail folders (the well-known ones go by their role).</summary>
    private async Task<(List<string> Accounts, List<string> Folders)> NamesAsync(CancellationToken ct)
    {
        var accounts = await queries.GetAccountsAsync(ct).ConfigureAwait(false);
        var folderNames = new List<string?>();
        foreach (var account in accounts.OrderBy(static account => account.Order))
        {
            var folders = await queries.GetFoldersAsync(account.Id, ct).ConfigureAwait(false);
            folderNames.AddRange(folders.Where(static folder => !folder.IsHidden && folder.SpecialFolderType == SpecialFolderType.Other).Select(static folder => folder.ResolvedDisplayName));
        }

        return (AssistantReadingPrompts.Names(accounts.OrderBy(static account => account.Order).Select(static account => account.Name), AssistantReadingPrompts.MaxAccounts),
            AssistantReadingPrompts.Names(folderNames, AssistantReadingPrompts.MaxFolders));
    }

    private static string Language(string? culture)
        => culture is { Length: >= 2 } && char.IsLetter(culture[0]) && char.IsLetter(culture[1]) ? culture[..2].ToLowerInvariant() : "en";
}

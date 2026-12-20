#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;

namespace Wino.Services.Intelligence;

/// <summary>
/// The providers and the writing tools selection in the configuration store, each key in <see cref="AiProviderKeyStore"/>.
/// A ChatGPT provider has no key: its <see cref="AiProvider.HasApiKey"/> follows the ChatGPT account of this device.
/// </summary>
public sealed class AiProviderService : IAiProviderService, IRecipient<ChatGptAccountChanged>
{
    // Stored setting names: never change them.
    private const string ProvidersKey = "AiProviders";
    private const string WritingToolsProviderKey = "AiWritingToolsProviderId";
    private const string TestOperation = "test";

    private readonly ILogger _logger = Log.ForContext<AiProviderService>();
    private readonly IConfigurationService _configuration;
    private readonly AiProviderKeyStore _keys;
    private readonly IReadOnlyDictionary<AiProviderKind, IAiProviderConnector> _connectors;
    private readonly IMessenger _messenger;
    private readonly IChatGptAccountService _chatGpt;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<AiProvider> _providers;
    private Guid? _writingToolsProviderId;

    public AiProviderService(IConfigurationService configuration, AiProviderKeyStore keys, IEnumerable<IAiProviderConnector> connectors, IMessenger messenger, IChatGptAccountService chatGpt)
    {
        _configuration = configuration;
        _keys = keys;
        _connectors = connectors.ToDictionary(static connector => connector.Kind);
        _messenger = messenger;
        _chatGpt = chatGpt;
        _providers = WithChatGptAccount(LoadProviders(), chatGpt.State);
        _writingToolsProviderId = Guid.TryParse(_configuration.Get<string?>(WritingToolsProviderKey, null), out var id) && _providers.Any(x => x.Id == id) ? id : null;
        messenger.Register<ChatGptAccountChanged>(this);
    }

    public IReadOnlyList<AiProvider> Providers => _providers;

    public AiProvider? WritingToolsProvider
    {
        get
        {
            var id = _writingToolsProviderId;
            return id is null ? null : _providers.FirstOrDefault(x => x.Id == id);
        }
    }

    public async Task SaveAsync(AiProviderDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var defaults = AiProviderDefaults.For(draft.Kind);
            var id = draft.Id == Guid.Empty ? Guid.NewGuid() : draft.Id;
            var existing = _providers.FirstOrDefault(x => x.Id == id);
            var endpoint = defaults.HasEditableEndpoint ? draft.Endpoint.Trim() : defaults.Endpoint;
            var apiKey = defaults.RequiresSignIn ? null : draft.ApiKey?.Trim() ?? (existing is null || CanReuseStoredKey(existing, draft.Kind, endpoint) ? null : string.Empty);

            if (apiKey is { Length: > 0 })
                await Task.Run(() => _keys.Write(id, apiKey), cancellationToken).ConfigureAwait(false);
            else if (apiKey is not null && existing?.HasApiKey == true)
                await Task.Run(() => _keys.Delete(id), cancellationToken).ConfigureAwait(false);

            var provider = new AiProvider(
                id,
                draft.Kind,
                string.IsNullOrWhiteSpace(draft.Name) ? defaults.Name : draft.Name.Trim(),
                endpoint,
                draft.Model.Trim(),
                defaults.RequiresSignIn ? _chatGpt.State.IsReady : apiKey is null ? existing?.HasApiKey == true : apiKey.Length > 0);

            var providers = _providers.ToList();
            var index = providers.FindIndex(x => x.Id == id);
            if (index >= 0)
                providers[index] = provider;
            else
                providers.Add(provider);

            var selected = _providers.Count == 0 && _writingToolsProviderId is null ? id : _writingToolsProviderId;
            Store(providers, selected);
        }
        finally
        {
            _gate.Release();
        }

        _messenger.Send(new AiProvidersChanged());
    }

    public async Task RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        bool forgetChatGpt;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_providers.FirstOrDefault(x => x.Id == id) is not { } removed)
                return;

            // The ChatGPT account serves no other provider once its last one is gone: removing it leaves nothing of the account here.
            forgetChatGpt = removed.Kind == AiProviderKind.ChatGpt && _providers.Count(x => x.Kind == AiProviderKind.ChatGpt) == 1;

            await Task.Run(() => _keys.Delete(id), cancellationToken).ConfigureAwait(false);
            Store(_providers.Where(x => x.Id != id).ToList(), _writingToolsProviderId == id ? null : _writingToolsProviderId);
        }
        finally
        {
            _gate.Release();
        }

        _messenger.Send(new AiProvidersChanged());
        if (forgetChatGpt)
            await _chatGpt.ForgetAccountAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public void Receive(ChatGptAccountChanged message)
    {
        _gate.Wait();
        try
        {
            var providers = WithChatGptAccount(_providers, message.State);
            if (providers.SequenceEqual(_providers))
                return;

            Store(providers, _writingToolsProviderId);
        }
        finally
        {
            _gate.Release();
        }

        _messenger.Send(new AiProvidersChanged());
    }

    public async Task SelectForWritingToolsAsync(Guid? id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (id is { } value && _providers.All(x => x.Id != value))
                throw new ArgumentException("No AI provider has this id.", nameof(id));
            if (_writingToolsProviderId == id)
                return;

            Store([.. _providers], id);
        }
        finally
        {
            _gate.Release();
        }

        _messenger.Send(new AiProvidersChanged());
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(AiProviderDraft draft, CancellationToken cancellationToken = default)
    {
        var connection = await CreateConnectionAsync(draft, cancellationToken).ConfigureAwait(false);
        var connector = GetConnector(connection.Kind);
        try
        {
            return await connector.ListModelsAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not AiProviderException)
        {
            var failure = exception is OperationCanceledException ? new AiProviderFailure(AiProviderError.Unreachable, false) : connector.Classify(exception);
            _logger.Warning("Listing the models of {Kind} failed: {Error} {Detail}", connection.Kind, failure.Error, failure.Detail);
            throw new AiProviderException(failure.Error, connection.Endpoint, connection.Model, exception) { Kind = connection.Kind, Detail = failure.Detail };
        }
    }

    public async Task TestAsync(AiProviderDraft draft, CancellationToken cancellationToken = default)
    {
        var connection = await CreateConnectionAsync(draft, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connection.Model))
            throw new AiProviderException(AiProviderError.ModelNotFound, connection.Endpoint, connection.Model);

        using var client = new AiTextClient(GetConnector(connection.Kind), connection);
        await client.CompleteAsync(TestOperation, MailTextPrompts.TestSystem, MailTextPrompts.TestUser, AiTextEffort.Low, 1024, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the stored provider for its model list, which carries no mail and costs nothing: automatic sorting uses it to
    /// see whether a server answers again before it sends mail. Throws <see cref="AiProviderException"/>.
    /// </summary>
    internal async Task ProbeAsync(Guid providerId, CancellationToken cancellationToken)
    {
        if (_providers.FirstOrDefault(x => x.Id == providerId) is not { } provider || !AiProviderDefaults.IsComplete(provider))
            throw new IntelligenceNotConfiguredException();

        await ListModelsAsync(new AiProviderDraft(provider.Id, provider.Kind, provider.Name, provider.Endpoint, provider.Model, null), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A client for the provider selected for the writing tools; throws <see cref="IntelligenceNotConfiguredException"/> without a complete one.</summary>
    public Task<AiTextClient> CreateWritingToolsClientAsync(CancellationToken cancellationToken)
        => CreateClientAsync(WritingToolsProvider, cancellationToken);

    /// <summary>A client for the provider <paramref name="providerId"/> (the one chosen for translation); throws <see cref="IntelligenceNotConfiguredException"/> when it is gone or incomplete.</summary>
    public Task<AiTextClient> CreateClientAsync(Guid providerId, CancellationToken cancellationToken)
        => CreateClientAsync(_providers.FirstOrDefault(x => x.Id == providerId), cancellationToken);

    private async Task<AiTextClient> CreateClientAsync(AiProvider? chosen, CancellationToken cancellationToken)
    {
        if (chosen is not { } provider || !AiProviderDefaults.IsComplete(provider))
            throw new IntelligenceNotConfiguredException();

        if (AiProviderDefaults.For(provider.Kind).RequiresSignIn)
            return new AiTextClient(GetConnector(provider.Kind), new AiProviderConnection(provider.Kind, provider.Endpoint, provider.Model, null));

        var apiKey = provider.HasApiKey ? await Task.Run(() => _keys.Read(provider.Id), cancellationToken).ConfigureAwait(false) : null;
        if (AiProviderDefaults.For(provider.Kind).RequiresApiKey && string.IsNullOrEmpty(apiKey))
            throw new AiProviderException(AiProviderError.Unauthorized, provider.Endpoint, provider.Model);

        return new AiTextClient(GetConnector(provider.Kind), new AiProviderConnection(provider.Kind, provider.Endpoint, provider.Model, apiKey));
    }

    private async Task<AiProviderConnection> CreateConnectionAsync(AiProviderDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var defaults = AiProviderDefaults.For(draft.Kind);
        var endpoint = defaults.HasEditableEndpoint ? draft.Endpoint.Trim() : defaults.Endpoint;
        if (!AiProviderDefaults.IsValidEndpoint(endpoint))
            throw new AiProviderException(AiProviderError.Unreachable, endpoint, draft.Model) { Kind = draft.Kind };

        if (defaults.RequiresSignIn)
        {
            if (!_chatGpt.State.IsSignedIn)
                throw new AiProviderException(AiProviderError.Unauthorized, endpoint, draft.Model) { Kind = draft.Kind, Detail = AiProviderErrorDetail.ChatGptSignedOut };

            return new AiProviderConnection(draft.Kind, endpoint, draft.Model.Trim(), null);
        }

        var apiKey = draft.ApiKey?.Trim();
        if (apiKey is null && _providers.FirstOrDefault(x => x.Id == draft.Id) is { HasApiKey: true } stored && CanReuseStoredKey(stored, draft.Kind, endpoint))
            apiKey = await Task.Run(() => _keys.Read(stored.Id), cancellationToken).ConfigureAwait(false);

        if (defaults.RequiresApiKey && string.IsNullOrEmpty(apiKey))
            throw new AiProviderException(AiProviderError.Unauthorized, endpoint, draft.Model) { Kind = draft.Kind };

        return new AiProviderConnection(draft.Kind, endpoint, draft.Model.Trim(), string.IsNullOrEmpty(apiKey) ? null : apiKey);
    }

    /// <summary>A stored key goes only where it was typed for: never to another kind, and never to another scheme, host or port.</summary>
    private static bool CanReuseStoredKey(AiProvider stored, AiProviderKind kind, string endpoint)
        => stored.Kind == kind && AiProviderDefaults.IsSameOrigin(stored.Endpoint, endpoint);

    /// <summary>A ChatGPT provider is complete only while its account is ready (signed in, plan usage granted, consent given).</summary>
    private static List<AiProvider> WithChatGptAccount(IEnumerable<AiProvider> providers, ChatGptAccountState state)
        => providers.Select(x => x.Kind == AiProviderKind.ChatGpt && x.HasApiKey != state.IsReady ? x with { HasApiKey = state.IsReady } : x).ToList();

    private IAiProviderConnector GetConnector(AiProviderKind kind)
        => _connectors.TryGetValue(kind, out var connector)
            ? connector
            : throw new InvalidOperationException($"No connector is registered for {kind}.");

    private List<AiProvider> LoadProviders()
    {
        var json = _configuration.Get<string?>(ProvidersKey, null);
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize(json, AiProviderJsonContext.Default.ListAiProvider)?
                .Where(x => Enum.IsDefined(x.Kind))
                .ToList() ?? [];
        }
        catch (JsonException exception)
        {
            _logger.Error(exception, "The stored AI providers could not be read");
            return [];
        }
    }

    private void Store(List<AiProvider> providers, Guid? writingToolsProviderId)
    {
        _configuration.Set(ProvidersKey, JsonSerializer.Serialize(providers, AiProviderJsonContext.Default.ListAiProvider));
        if (writingToolsProviderId is { } id)
            _configuration.Set(WritingToolsProviderKey, id.ToString("D"));
        else
            _configuration.Remove(WritingToolsProviderKey);

        _providers = providers;
        _writingToolsProviderId = writingToolsProviderId;
    }
}

[JsonSerializable(typeof(List<AiProvider>))]
internal sealed partial class AiProviderJsonContext : JsonSerializerContext;

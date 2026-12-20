#nullable enable
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.Client.Shell;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Services.LocalAi.Translation;

namespace Wino.Services.Intelligence;

/// <summary>
/// Summary and rewrite are available exactly when the provider selected for them is complete. Translation is available
/// when its engine can serve it: on this device when the device supports it, or the provider chosen for translation
/// when it is complete. Classification is available exactly when a complete provider is chosen for sorting and the user
/// agreed to it (<see cref="MailSortingService"/>), and the assistant exactly when a complete provider is chosen for it and
/// agreed to (<see cref="AssistantProviderService"/>). Decided from the stored settings only,
/// without a network call.
/// </summary>
public sealed class IntelligenceAccessService : IIntelligenceAccessService, IRecipient<AiProvidersChanged>, IRecipient<PreferenceChangedMessage>, IRecipient<MailSortingStateChanged>, IRecipient<AssistantProviderStateChanged>
{
    private readonly IAiProviderService _providers;
    private readonly ILocalTranslationService _localTranslation;
    private readonly IPreferencesService _preferences;
    private readonly MailSortingService _sorting;
    private readonly AssistantProviderService _assistant;
    private readonly IMessenger _messenger;
    private int _available;

    public IntelligenceAccessService(IAiProviderService providers, ILocalTranslationService localTranslation, IPreferencesService preferences, MailSortingService sorting, AssistantProviderService assistant, IMessenger messenger)
    {
        _providers = providers;
        _localTranslation = localTranslation;
        _preferences = preferences;
        _sorting = sorting;
        _assistant = assistant;
        _messenger = messenger;
        _available = (int)Compute();
        messenger.Register<AiProvidersChanged>(this);
        messenger.Register<PreferenceChangedMessage>(this);
        messenger.Register<MailSortingStateChanged>(this);
        messenger.Register<AssistantProviderStateChanged>(this);
    }

    public IntelligenceFeatures Available => (IntelligenceFeatures)Volatile.Read(ref _available);

    public bool IsAvailable(IntelligenceFeatures feature) => (Available & feature) == feature;

    public Task<IntelligenceFeatures> RefreshAsync(CancellationToken cancellationToken = default)
    {
        Update();
        return Task.FromResult(Available);
    }

    public void Receive(AiProvidersChanged message) => Update();

    public void Receive(PreferenceChangedMessage message)
    {
        if (message.PropertyName == nameof(IPreferencesService.AiTranslationProviderId))
            Update();
    }

    public void Receive(MailSortingStateChanged message) => Update();

    public void Receive(AssistantProviderStateChanged message) => Update();

    private void Update()
    {
        var available = Compute();
        if (Interlocked.Exchange(ref _available, (int)available) != (int)available)
            _messenger.Send(new IntelligenceAccessChanged(available));
    }

    private IntelligenceFeatures Compute()
    {
        var writingProvider = _providers.WritingToolsProvider is { } provider && AiProviderDefaults.IsComplete(provider);
        var features = writingProvider ? IntelligenceFeatures.Summary | IntelligenceFeatures.Rewrite : IntelligenceFeatures.None;
        if (IsTranslationEngineAvailable())
            features |= IntelligenceFeatures.Translation;
        if (_sorting.State.IsClassificationAvailable)
            features |= IntelligenceFeatures.Classification;
        if (_assistant.State.IsReady)
            features |= IntelligenceFeatures.Assistant;

        return features;
    }

    /// <summary>The engine chosen for translation can serve it: no fallback to the other engine.</summary>
    private bool IsTranslationEngineAvailable()
        => TranslationEngineChoice.Resolve(_preferences, _providers).Kind switch
        {
            TranslationEngineKind.OnDevice => _localTranslation.IsSupported,
            TranslationEngineKind.Provider => true,
            _ => false,
        };
}

#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Messaging.UI;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Services.Intelligence;

/// <summary>
/// The written assistant's provider choice and the agreement bound to it, stored on this device only (never exported,
/// never in a backup). The agreement names the provider's id, kind and address, and for ChatGPT the sign-in it was given
/// during: choosing another provider, None included, withdraws it, and so do removing the provider, changing its kind or
/// address, and signing out of ChatGPT; a later sign-in, to the same account or another, asks again. A removed or
/// incomplete provider turns the assistant off with a reason; there is never a fallback to another provider.
/// </summary>
public sealed class AssistantProviderService : IAssistantProviderService, IRecipient<AiProvidersChanged>, IRecipient<ChatGptAccountChanged>, IDisposable
{
    // Stored setting names: never change them.
    private const string ProviderKey = "AiAssistantProviderId";
    private const string AgreementKey = "AiAssistantAgreement";

    private readonly ILogger _logger = Log.ForContext<AssistantProviderService>();
    private readonly AiProviderService _providers;
    private readonly IChatGptAccountService _chatGpt;
    private readonly IConfigurationService _configuration;
    private readonly IMessenger _messenger;
    private readonly Lock _gate = new();
    private Guid? _providerId;
    private Agreement? _agreement;
    private AssistantProviderState? _lastPublished;

    public AssistantProviderService(AiProviderService providers, IChatGptAccountService chatGpt, IConfigurationService configuration, IMessenger messenger)
    {
        _providers = providers;
        _chatGpt = chatGpt;
        _configuration = configuration;
        _messenger = messenger;
        _providerId = Guid.TryParse(configuration.Get<string?>(ProviderKey, null), out var id) && id != Guid.Empty ? id : null;
        _agreement = Agreement.Parse(configuration.Get<string?>(AgreementKey, null));

        // An agreement stored for a provider that has since gone or moved is not kept until the next change.
        if (_agreement is { } stored && (_providers.Providers.FirstOrDefault(x => x.Id == stored.ProviderId) is not { } provider || !stored.Matches(provider, chatGpt.State) || stored.ProviderId != _providerId))
        {
            _agreement = null;
            _configuration.Remove(AgreementKey);
        }

        messenger.Register<AiProvidersChanged>(this);
        messenger.Register<ChatGptAccountChanged>(this);
        _lastPublished = Compute();
    }

    public AssistantProviderState State => Compute();

    /// <summary>The provider each request goes to: chosen, complete and agreed to; null otherwise.</summary>
    internal AiProvider? ReadyProvider
    {
        get
        {
            var state = Compute();
            return state.IsReady ? _providers.Providers.FirstOrDefault(x => x.Id == state.ProviderId) : null;
        }
    }

    public Task SelectProviderAsync(Guid? providerId, CancellationToken cancellationToken = default)
    {
        if (providerId is { } id && _providers.Providers.All(x => x.Id != id))
            throw new ArgumentException("No AI provider has this id.", nameof(providerId));

        lock (_gate)
        {
            if (_providerId == providerId)
                return Task.CompletedTask;

            _providerId = providerId;
            if (providerId is { } value)
                _configuration.Set(ProviderKey, value.ToString("D"));
            else
                _configuration.Remove(ProviderKey);

            // Any other choice, None included, ends the agreement: choosing a provider again always asks again.
            WithdrawLocked();
        }

        _logger.Information("Assistant provider {Choice}", providerId is null ? "none" : "chosen");
        Publish();
        return Task.CompletedTask;
    }

    public AssistantAgreementText GetAgreementText()
    {
        var state = Compute();
        if (state.ProviderId is not { } providerId || _providers.Providers.FirstOrDefault(x => x.Id == providerId) is not { } provider)
            throw new InvalidOperationException("No provider is chosen for the assistant.");

        var name = provider.Name;
        var address = DisplayAddress(provider);
        var parts = new[]
        {
            string.Format(Translator.Assistant_AgreementSendFormat, name, address),
            Translator.Assistant_AgreementWhatIsSent,
            Translator.Assistant_AgreementNotSent,
            Translator.Assistant_AgreementPlan,
            Translator.Assistant_AgreementStop,
        };

        return new AssistantAgreementText(
            providerId,
            name,
            address,
            string.Format(Translator.Assistant_AgreementTitleFormat, name),
            string.Join("\n\n", parts),
            Translator.Assistant_AgreeButton);
    }

    public Task AgreeAsync(Guid providerId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_providerId != providerId || _providers.Providers.FirstOrDefault(x => x.Id == providerId) is not { } provider)
                throw new InvalidOperationException("Only the provider chosen for the assistant can be agreed to.");
            if (!AiProviderDefaults.IsComplete(provider))
                throw new InvalidOperationException("The provider chosen for the assistant is not complete.");

            _agreement = new Agreement(provider.Id, provider.Kind, provider.Endpoint, DateTimeOffset.UtcNow, provider.Kind == AiProviderKind.ChatGpt ? _chatGpt.State.SignInId : null);
            _configuration.Set(AgreementKey, _agreement.Format());
        }

        _logger.Information("Assistant agreed to for a {Kind} provider", Compute().ProviderKind);
        Publish();
        return Task.CompletedTask;
    }

    public Task WithdrawAgreementAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_agreement is null)
                return Task.CompletedTask;

            WithdrawLocked();
        }

        _logger.Information("Assistant agreement withdrawn");
        Publish();
        return Task.CompletedTask;
    }

    public void Receive(AiProvidersChanged message)
    {
        // A provider removed, or edited to another kind or address, loses the agreement for good: setting the old
        // address back later asks again.
        var withdrawn = false;
        lock (_gate)
        {
            if (_agreement is { } agreement &&
                _providers.Providers.FirstOrDefault(x => x.Id == agreement.ProviderId) is var provider &&
                (provider is null || !agreement.Matches(provider, _chatGpt.State)))
            {
                WithdrawLocked();
                withdrawn = true;
            }
        }

        if (withdrawn)
            _logger.Information("Assistant agreement withdrawn: the provider was removed or its address changed");

        Publish();
    }

    public void Receive(ChatGptAccountChanged message)
    {
        // The agreement was given during one ChatGPT sign-in: signing out ends it, and any other sign-in asks again.
        var withdrawn = false;
        lock (_gate)
        {
            if (_agreement is { Kind: AiProviderKind.ChatGpt } agreement && agreement.SignInId != message.State.SignInId)
            {
                WithdrawLocked();
                withdrawn = true;
            }
        }

        if (withdrawn)
            _logger.Information("Assistant agreement withdrawn: the ChatGPT sign-in it was given during ended");

        Publish();
    }

    public void Dispose() => _messenger.UnregisterAll(this);

    private AssistantProviderState Compute()
    {
        Guid? providerId;
        Agreement? agreement;
        lock (_gate)
            (providerId, agreement) = (_providerId, _agreement);

        var provider = providerId is { } id ? _providers.Providers.FirstOrDefault(x => x.Id == id) : null;
        var name = provider?.Name ?? string.Empty;
        var address = provider is null ? string.Empty : DisplayAddress(provider);
        var agreedUtc = provider is not null && agreement is not null && agreement.Matches(provider, _chatGpt.State) ? agreement.AgreedUtc : (DateTimeOffset?)null;

        AssistantProviderStatus status;
        if (providerId is null)
            status = AssistantProviderStatus.Off;
        else if (provider is null)
            status = AssistantProviderStatus.ProviderMissing;
        else if (!AiProviderDefaults.IsComplete(provider))
            status = AssistantProviderStatus.ProviderIncomplete;
        else if (agreedUtc is null)
            status = AssistantProviderStatus.AgreementRequired;
        else
            status = AssistantProviderStatus.Ready;

        var text = status switch
        {
            AssistantProviderStatus.Off => Translator.Assistant_StatusOff,
            AssistantProviderStatus.ProviderMissing => Translator.Assistant_StatusProviderMissing,
            AssistantProviderStatus.ProviderIncomplete => string.Format(Translator.Assistant_StatusProviderIncompleteFormat, name),
            AssistantProviderStatus.AgreementRequired => string.Format(Translator.Assistant_StatusAgreementRequiredFormat, name),
            _ => string.Format(Translator.Assistant_StatusReadyFormat, name),
        };

        return new AssistantProviderState(status, providerId, name, address, provider?.Kind, agreedUtc, text);
    }

    private void Publish()
    {
        var state = Compute();
        lock (_gate)
        {
            if (state == _lastPublished)
                return;

            _lastPublished = state;
        }

        _messenger.Send(new AssistantProviderStateChanged(state));
    }

    private void WithdrawLocked()
    {
        _agreement = null;
        _configuration.Remove(AgreementKey);
    }

    private static string DisplayAddress(AiProvider provider)
    {
        var defaults = AiProviderDefaults.For(provider.Kind);
        return defaults.HasEditableEndpoint ? provider.Endpoint : defaults.Endpoint;
    }

    /// <summary>The agreement: to which provider (id, kind and address as they were shown, and for ChatGPT the sign-in), and when.</summary>
    private sealed record Agreement(Guid ProviderId, AiProviderKind Kind, string Endpoint, DateTimeOffset AgreedUtc, string? SignInId)
    {
        /// <summary>Another provider, kind, address or ChatGPT sign-in than the one agreed to asks again.</summary>
        public bool Matches(AiProvider provider, ChatGptAccountState chatGpt)
            => provider.Id == ProviderId && provider.Kind == Kind &&
               string.Equals(provider.Endpoint.Trim().TrimEnd('/'), Endpoint.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase) &&
               (Kind != AiProviderKind.ChatGpt || (SignInId is not null && SignInId == chatGpt.SignInId));

        public string Format()
            => string.Join('|', ProviderId.ToString("D"), ((int)Kind).ToString(CultureInfo.InvariantCulture), AgreedUtc.UtcTicks.ToString(CultureInfo.InvariantCulture), SignInId ?? string.Empty, Endpoint);

        public static Agreement? Parse(string? stored)
        {
            var parts = stored?.Split('|', 5);
            // Saved before the ChatGPT sign-in was recorded: kept for other providers, asked again for ChatGPT.
            if (parts is [var oldId, var oldKind, var oldTicks, var oldEndpoint])
                parts = [oldId, oldKind, oldTicks, string.Empty, oldEndpoint];
            return parts is [var id, var kind, var ticks, var signInId, var endpoint] &&
                   Guid.TryParse(id, out var providerId) &&
                   int.TryParse(kind, NumberStyles.None, CultureInfo.InvariantCulture, out var kindValue) && Enum.IsDefined((AiProviderKind)kindValue) &&
                   long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var utcTicks) && utcTicks > 0
                ? new Agreement(providerId, (AiProviderKind)kindValue, endpoint, new DateTimeOffset(utcTicks, TimeSpan.Zero), signInId.Length > 0 ? signInId : null)
                : null;
        }
    }
}

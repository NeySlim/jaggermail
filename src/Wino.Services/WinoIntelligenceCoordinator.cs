#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models.Ai;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.LocalAi;
using Wino.Core.Domain.Models.SemanticIndexing;
using Wino.Mail.Contracts.Content;
using Wino.Services.ContentProcessing;
using Wino.Services.Extensions;
using Wino.Services.Intelligence;
using Wino.Services.LocalAi.Translation;
using Wino.Services.Interfaces;

namespace Wino.Services;

public sealed partial class WinoIntelligenceCoordinator(
    IIntelligenceAccessService access,
    IAiProviderService aiProviders,
    IMailTextGenerator textGenerator,
    ILocalTranslationService localTranslation,
    IMailIntelligenceCoordinator mailIntelligenceCoordinator,
    IIntelligenceMessageContextResolver messageResolver,
    IMimeFileService mimeFileService,
    IPreferencesService preferencesService,
    IWinoLogger logger,
    IMailContentProjector contentProjector) : IWinoIntelligenceCoordinator, IDisposable
{
    private readonly ConcurrentDictionary<Guid, PendingRequest> _requests = new();

    public async Task<WinoIntelligenceSnapshot> GetSnapshotAsync(
        WinoIntelligenceContext context,
        CancellationToken cancellationToken = default)
    {
        var summary = access.IsAvailable(IntelligenceFeatures.Summary);
        var translation = access.IsAvailable(IntelligenceFeatures.Translation);
        var classification = access.IsAvailable(IntelligenceFeatures.Classification);
        if (!summary && !translation && !classification)
            return WinoIntelligenceSnapshot.Hidden;

        try
        {
            var processingAvailable = classification && context.IsSemanticIndexingEnabled && RemoteMessageIdentity.IsSupported(context.ProviderType) &&
                                      await messageResolver.FindCandidateAsync(context.LocalAccountId, context.MessageId, cancellationToken).ConfigureAwait(false) is not null;
            var state = processingAvailable
                ? await mailIntelligenceCoordinator.GetMessageStateAsync(context.LocalAccountId, context.MessageId, cancellationToken).ConfigureAwait(false)
                : MailMessageIntelligenceState.Unsupported;

            var cachedSummary = summary
                ? await mimeFileService.GetSummaryTextAsync(
                    context.LocalAccountId,
                    context.FileId,
                    CreateSummaryCacheKey(GetInferenceProjection(context), ResolveSummaryLanguage()),
                    cancellationToken).ConfigureAwait(false)
                : null;

            return new WinoIntelligenceSnapshot(
                true,
                summary,
                translation,
                processingAvailable,
                state,
                context.IntelligenceMetadata,
                string.IsNullOrWhiteSpace(cachedSummary) ? null : cachedSummary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.CaptureException(exception, "LoadWinoIntelligenceSnapshot");
            return WinoIntelligenceSnapshot.Hidden;
        }
    }

    public async Task RequestProcessingAsync(WinoIntelligenceContext context, CancellationToken cancellationToken = default)
    {
        var snapshot = await GetSnapshotAsync(context, cancellationToken).ConfigureAwait(false);
        if (!snapshot.IsProcessingAvailable)
            throw new IntelligenceNotConfiguredException();

        await mailIntelligenceCoordinator.ProcessMessageAsync(context.LocalAccountId, context.MessageId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Summaries follow the language chosen in Intelligence settings; the preference falls back to the display language.
    /// </summary>
    private string ResolveSummaryLanguage() => preferencesService.AiSummarizeLanguageCode;

    public Task<WinoIntelligenceOperationResult<string>> SummarizeAsync(
        WinoIntelligenceContext context,
        Guid requestId,
        CancellationToken cancellationToken = default)
        => RunAsync(context.ContentKey, requestId, async token =>
        {
            RequireFeature(IntelligenceFeatures.Summary);
            var language = ResolveSummaryLanguage();
            var projection = GetInferenceProjection(context);
            var cacheKey = CreateSummaryCacheKey(projection, language);
            var cached = await mimeFileService.GetSummaryTextAsync(context.LocalAccountId, context.FileId, cacheKey, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(cached))
                return cached;

            var segments = CreateSummarySegments(projection.Segments);
            if (segments.Count == 0)
                throw new IntelligenceRequestException(Translator.Intelligence_ContentEmpty);

            var summary = await textGenerator.SummarizeAsync(segments, language, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(summary))
                throw new IntelligenceRequestException(Translator.Intelligence_RequestFailed);

            await mimeFileService.SaveSummaryTextAsync(context.LocalAccountId, context.FileId, cacheKey, summary, token).ConfigureAwait(false);
            return summary;
        }, cancellationToken);

    public async Task<WinoIntelligenceOperationResult<MailTranslationResult>> TranslateAsync(
        WinoIntelligenceContext context,
        Guid requestId,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        string? notice = null;
        LocalTranslationRequirement? required = null;
        var onDevice = false;
        var result = await RunAsync(context.ContentKey, requestId, async token =>
        {
            // The router: the engine comes from the translation preference only, never from what happens to work.
            var choice = TranslationEngineChoice.Resolve(preferencesService, aiProviders);
            if (choice.Kind == TranslationEngineKind.ProviderMissing)
                throw new IntelligenceRequestException(Translator.LocalTranslation_ProviderMissing);
            RequireFeature(IntelligenceFeatures.Translation);

            var projection = context.TranslationProjection ??
                             contentProjector.Project(context.Html, MailContentProjectionProfile.Translation).Projection;
            if (projection.Segments.Count == 0)
                throw new IntelligenceRequestException(Translator.Intelligence_ContentEmpty);

            string cacheKey;
            if (choice.Kind == TranslationEngineKind.OnDevice)
            {
                onDevice = true;
                var named = LocalTranslationLanguages.Normalize(sourceLanguage);
                var source = named
                             ?? localTranslation.DetectLanguage(string.Join('\n', projection.Segments.Select(static s => s.Text)))
                             ?? throw new IntelligenceRequestException(Translator.LocalTranslation_LanguageNotDetected);
                var target = LocalTranslationLanguages.Normalize(targetLanguage) ?? throw new IntelligenceRequestException(Translator.Intelligence_RequestFailed);
                if (source == target)
                    throw new IntelligenceRequestException(string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_AlreadyInLanguageFormat, LocalTranslationLanguages.DisplayName(target)));

                var requirement = await localTranslation.GetRequirementAsync(source, target, token).ConfigureAwait(false);
                if (!requirement.IsOffered)
                    throw PairNotOffered(source, target);

                // Nothing is translated or downloaded until the user agreed: the screen gets what is needed and asks.
                if (!requirement.IsReady)
                {
                    required = requirement;
                    return null!;
                }

                var installed = await localTranslation.GetInstalledModelsAsync(token).ConfigureAwait(false);
                var modelKey = LocalTranslationService.CreateModelKey(requirement.Route, installed, target, otherLanguages: named is null);
                cacheKey = CreateTranslationCacheKey(projection, source, target, modelKey);
                if (await ReadCachedTranslationAsync(context, cacheKey, token).ConfigureAwait(false) is { } cachedLocal)
                    return cachedLocal;

                LocalTranslationResult local;
                try
                {
                    // The language as the user named it, or null: the service then detects it the same way as above and
                    // may translate a paragraph clearly in another language with another installed model.
                    local = await localTranslation.TranslateAsync([.. projection.Segments.Select(static s => s.Text)], named, target, token).ConfigureAwait(false);
                }
                catch (LocalTranslationException exception) when (exception.Error == LocalTranslationError.NotInstalled)
                {
                    // Removed between the check and the translation: ask again.
                    required = await localTranslation.GetRequirementAsync(source, target, token).ConfigureAwait(false);
                    if (required.IsReady)
                        throw new IntelligenceRequestException(Translator.LocalTranslation_Failed);
                    return null!;
                }

                var translatedLocal = new MailTranslationResult(
                    local.SourceLanguage,
                    [.. projection.Segments.Select((segment, index) => new MailTranslation(segment.Id, local.Texts[index]))]);
                if (local.UntranslatedTexts > 0)
                {
                    notice = PartialNotice(local.UntranslatedTexts, projection.Segments.Count);
                    return translatedLocal;
                }

                // Same key as the lookup above unless a model was found damaged and left out while translating.
                await SaveCachedTranslationAsync(context, CreateTranslationCacheKey(projection, source, target, local.ModelKey), translatedLocal, token).ConfigureAwait(false);
                return translatedLocal;
            }

            var provider = choice.Provider!;

            // A mail already in the target language sends nothing. Only the on-device word lists decide here; when they
            // do not, the provider is asked as before.
            var providerSource = string.IsNullOrWhiteSpace(sourceLanguage)
                ? MailTextLanguage.Detect(ProtectedProjectionMarker().Replace(string.Join('\n', projection.Segments.Select(static s => s.Text)), " "))
                : sourceLanguage;
            if (LocalTranslationLanguages.Normalize(providerSource) is { } knownSource && knownSource == LocalTranslationLanguages.Normalize(targetLanguage))
                throw new IntelligenceRequestException(string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_AlreadyInLanguageFormat, LocalTranslationLanguages.DisplayName(knownSource)));

            cacheKey =CreateTranslationCacheKey(projection, sourceLanguage ?? "detect", targetLanguage, ProviderCacheKey(provider));
            if (await ReadCachedTranslationAsync(context, cacheKey, token).ConfigureAwait(false) is { } cached)
                return cached;

            var (translated, untranslated) = await textGenerator.TranslateAsync(provider.Id, projection.Segments, sourceLanguage, targetLanguage, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(translated.DetectedSourceLanguage) || translated.Translations.Count == 0)
                throw new IntelligenceRequestException(Translator.Intelligence_RequestFailed);

            // A partial result is shown with a notice but not kept, so asking again retries the segments that stayed untranslated.
            if (untranslated > 0)
            {
                notice = PartialNotice(untranslated, projection.Segments.Count);
                return translated;
            }

            await SaveCachedTranslationAsync(context, cacheKey, translated, token).ConfigureAwait(false);
            return translated;
        }, cancellationToken).ConfigureAwait(false);

        if (result.IsCanceled)
            return result;
        if (required is not null && result.Error is null)
            return result with { Value = null, RequiredTranslationModels = required, IsTranslatedOnDevice = false };
        return result.Error is null ? result with { Notice = notice, IsTranslatedOnDevice = onDevice } : result;
    }

    public Task<WinoIntelligenceOperationResult<bool>> InstallTranslationModelsAsync(
        WinoIntelligenceContext context,
        Guid requestId,
        LocalTranslationRequirement requirement,
        IProgress<LocalTranslationInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => RunAsync(context.ContentKey, requestId, async token =>
        {
            ArgumentNullException.ThrowIfNull(requirement);
            if (TranslationEngineChoice.Resolve(preferencesService, aiProviders).Kind != TranslationEngineKind.OnDevice)
                throw new IntelligenceRequestException(Translator.Intelligence_RequestFailed);
            RequireFeature(IntelligenceFeatures.Translation);
            if (!requirement.IsOffered)
                throw PairNotOffered(requirement.SourceLanguage, requirement.TargetLanguage);

            await localTranslation.InstallAsync(requirement, progress, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private static string PartialNotice(int untranslated, int total)
        => untranslated == 1
            ? string.Format(CultureInfo.CurrentCulture, Translator.WinoIntelligence_TranslationPartialOneFormat, total)
            : string.Format(CultureInfo.CurrentCulture, Translator.WinoIntelligence_TranslationPartialFormat, untranslated, total);

    private static IntelligenceRequestException PairNotOffered(string source, string target)
        => new(string.Format(CultureInfo.CurrentCulture, Translator.LocalTranslation_PairNotOfferedFormat,
            LocalTranslationLanguages.DisplayName(source), LocalTranslationLanguages.DisplayName(target)));

    private static string DescribeLocalTranslationError(LocalTranslationException exception) => exception.Error switch
    {
        LocalTranslationError.NotOffered when exception.Pair is { } pair => PairNotOffered(pair.From, pair.To).Message,
        LocalTranslationError.LanguageNotDetected => Translator.LocalTranslation_LanguageNotDetected,
        LocalTranslationError.DownloadFailed => Translator.LocalTranslation_DownloadFailed,
        LocalTranslationError.NotEnoughSpace => Translator.LocalTranslation_NotEnoughSpace,
        LocalTranslationError.ModelDamaged => Translator.LocalTranslation_ModelDamaged,
        _ => Translator.LocalTranslation_Failed,
    };

    private async Task<MailTranslationResult?> ReadCachedTranslationAsync(WinoIntelligenceContext context, string cacheKey, CancellationToken cancellationToken)
    {
        var cached = await mimeFileService.GetTranslationMapJsonAsync(context.LocalAccountId, context.FileId, cacheKey, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(cached) ? null : JsonSerializer.Deserialize(cached, WinoIntelligenceJsonContext.Default.MailTranslationResult);
    }

    private Task SaveCachedTranslationAsync(WinoIntelligenceContext context, string cacheKey, MailTranslationResult result, CancellationToken cancellationToken)
        => mimeFileService.SaveTranslationMapJsonAsync(
            context.LocalAccountId,
            context.FileId,
            cacheKey,
            JsonSerializer.Serialize(result, WinoIntelligenceJsonContext.Default.MailTranslationResult),
            cancellationToken);

    public Task<WinoIntelligenceOperationResult<string>> RewriteDraftAsync(
        Guid localAccountId,
        Guid requestId,
        string html,
        string mode,
        CancellationToken cancellationToken = default)
        => RunAsync($"draft:{localAccountId:N}", requestId, async token =>
        {
            RequireFeature(IntelligenceFeatures.Rewrite);
            ArgumentException.ThrowIfNullOrWhiteSpace(mode);

            // Inline image data carries no text, so it does not count against the size limit. The generator keeps it
            // out of the request and puts it back in the answer.
            var textHtml = MailContentProjectorExtensions.RemoveEmbeddedImageData(html);
            if (string.IsNullOrWhiteSpace(textHtml))
                throw new IntelligenceRequestException(Translator.Intelligence_ContentEmpty);

            // Cutting a draft to fit would silently drop part of the user's message.
            if (textHtml.Length > DraftRewriteLimits.MaximumHtmlLength)
                throw new IntelligenceRequestException(Translator.Intelligence_DraftTooLarge);

            var rewritten = await textGenerator.RewriteAsync(html, mode, token).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(rewritten)
                ? throw new IntelligenceRequestException(Translator.Intelligence_RequestFailed)
                : rewritten;
        }, cancellationToken);

    public void CancelRequest(Guid requestId)
    {
        if (_requests.TryGetValue(requestId, out var pending))
            TryCancel(pending);
    }

    public void CancelContext(string contentKey)
    {
        foreach (var request in _requests.Where(x => string.Equals(x.Value.ContentKey, contentKey, StringComparison.Ordinal)).ToArray())
            TryCancel(request.Value);
    }

    public void Dispose()
    {
        foreach (var request in _requests.Values)
            TryCancel(request);
    }

    /// <summary>
    /// A request can finish on the thread pool between the lookup in <see cref="_requests"/> and the cancel, and its
    /// source is then already disposed: there is nothing left to cancel.
    /// </summary>
    private static void TryCancel(PendingRequest pending)
    {
        try
        {
            pending.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RequireFeature(IntelligenceFeatures feature)
    {
        if (!access.IsAvailable(feature))
            throw new IntelligenceNotConfiguredException();
    }

    private MailContentProjection GetInferenceProjection(WinoIntelligenceContext context)
        => context.InferenceProjection ?? contentProjector.Project(context.Html, MailContentProjectionProfile.Inference).Projection;

    private async Task<WinoIntelligenceOperationResult<T>> RunAsync<T>(
        string contentKey,
        Guid requestId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        CancelRequest(requestId);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new PendingRequest(contentKey, linked);
        _requests[requestId] = pending;
        try
        {
            var value = await action(linked.Token).ConfigureAwait(false);
            return new(requestId, contentKey, value, false, null);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            return new(requestId, contentKey, default, true, null);
        }
        catch (IntelligenceNotConfiguredException)
        {
            return new(requestId, contentKey, default, false, Translator.Intelligence_NotConfigured);
        }
        catch (IntelligenceRequestException exception)
        {
            return new(requestId, contentKey, default, false, exception.Message);
        }
        catch (AiProviderException exception)
        {
            return new(requestId, contentKey, default, false, AiProviderErrorText.Describe(exception));
        }
        catch (LocalTranslationException exception)
        {
            return new(requestId, contentKey, default, false, DescribeLocalTranslationError(exception));
        }
        catch (Exception exception)
        {
            logger.CaptureException(exception, "ExecuteWinoIntelligenceAction");
            return new(requestId, contentKey, default, false, Translator.Intelligence_RequestFailed);
        }
        finally
        {
            if (_requests.TryGetValue(requestId, out var current) && ReferenceEquals(current, pending))
                _requests.TryRemove(requestId, out _);
            linked.Dispose();
        }
    }

    private string CreateSummaryCacheKey(MailContentProjection projection, string language)
        => $"{projection.Version}-{projection.ContentHash}-{language}-{(aiProviders.WritingToolsProvider is { } provider ? ProviderCacheKey(provider) : "none")}";

    /// <summary>
    /// <paramref name="engineKey"/> names who translated: a provider's hash, or the on-device engine with every model
    /// version ("firefox:fr-en@2.0"), so another engine or a new model writes its own entry. The MIME store makes the
    /// key a safe file name.
    /// </summary>
    private static string CreateTranslationCacheKey(MailContentProjection projection, string sourceLanguage, string targetLanguage, string engineKey)
        => $"{projection.Version}-{projection.ContentHash}-{sourceLanguage}-{targetLanguage}-{engineKey}";

    /// <summary>Another kind or model writes another text. Hashed because a model name may be long or hold path characters.</summary>
    private static string ProviderCacheKey(AiProvider provider)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{(int)provider.Kind}\n{provider.Model}")))[..16];

    /// <summary>
    /// The mail text in pieces the generator can split further. The total is bounded because a longer mail costs many
    /// requests (paid ones with a cloud provider); such a mail fails with a message that names the bound instead of
    /// being summarized from its beginning only.
    /// </summary>
    private static List<MailContentSegment> CreateSummarySegments(IReadOnlyList<MailContentSegment> segments)
    {
        const int maximumSegmentLength = 10_000;
        const int maximumTotalLength = 120_000;
        var output = new List<MailContentSegment>();
        var remaining = maximumTotalLength;
        foreach (var segment in segments)
        {
            var text = ProtectedProjectionMarker().Replace(segment.Text, string.Empty).Trim();
            while (text.Length > 0)
            {
                if (remaining == 0)
                    throw new IntelligenceRequestException(string.Format(Translator.Intelligence_SummaryTooLong, maximumTotalLength.ToString("N0", CultureInfo.CurrentCulture)));

                var length = Math.Min(Math.Min(text.Length, maximumSegmentLength), remaining);
                if (length < text.Length)
                {
                    var split = text.LastIndexOfAny(['\r', '\n', ' '], length - 1, length);
                    if (split >= length / 2)
                        length = split + 1;
                }
                var chunk = text[..length].Trim();
                text = text[length..].TrimStart();
                if (chunk.Length == 0)
                    continue;
                output.Add(new MailContentSegment(
                    $"s{output.Count + 1:000000}",
                    MailContentSection.CurrentMessage,
                    segment.Kind,
                    chunk));
                remaining -= chunk.Length;
            }
        }
        return output;
    }

    [GeneratedRegex(@"⟦/?[ip]\d+⟧", RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedProjectionMarker();

    private sealed record PendingRequest(string ContentKey, CancellationTokenSource Cancellation);

    /// <summary>A request that cannot be done; the message is shown to the user as is.</summary>
    private sealed class IntelligenceRequestException(string message) : Exception(message);
}

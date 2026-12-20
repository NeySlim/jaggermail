#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.LocalAi;
using Wino.Mail.Contracts.Content;

namespace Wino.Core.Domain.Interfaces;

/// <summary>The reader header and composer side of mail intelligence: cached summary and translation, draft rewrite and per-message processing.</summary>
public interface IWinoIntelligenceCoordinator
{
    Task<WinoIntelligenceSnapshot> GetSnapshotAsync(WinoIntelligenceContext context, CancellationToken cancellationToken = default);
    Task RequestProcessingAsync(WinoIntelligenceContext context, CancellationToken cancellationToken = default);
    Task<WinoIntelligenceOperationResult<string>> SummarizeAsync(WinoIntelligenceContext context, Guid requestId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Translates the message with the engine chosen for translation (on this device or one provider; never the other one).
    /// On this device, when a model is missing, nothing is translated or downloaded: the result carries
    /// <see cref="WinoIntelligenceOperationResult{T}.RequiredTranslationModels"/> instead of a value.
    /// </summary>
    Task<WinoIntelligenceOperationResult<MailTranslationResult>> TranslateAsync(WinoIntelligenceContext context, Guid requestId, string? sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads and installs the models of <paramref name="requirement"/> (from <see cref="TranslateAsync"/>), only after the
    /// user agreed; then call <see cref="TranslateAsync"/> again. Cancel it with <see cref="CancelRequest"/> or
    /// <see cref="CancelContext"/>: the model being downloaded is not installed (with two models through English, a first
    /// one already complete stays installed). The value is true once everything is installed.
    /// </summary>
    Task<WinoIntelligenceOperationResult<bool>> InstallTranslationModelsAsync(WinoIntelligenceContext context, Guid requestId, LocalTranslationRequirement requirement, IProgress<LocalTranslationInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Rewrites the author's own draft. The HTML is sent whole; a draft over <see cref="Models.Ai.DraftRewriteLimits"/>
    /// fails instead of being cut. Cancel it with <see cref="CancelRequest"/>.
    /// </summary>
    Task<WinoIntelligenceOperationResult<string>> RewriteDraftAsync(Guid localAccountId, Guid requestId, string html, string mode, CancellationToken cancellationToken = default);
    void CancelRequest(Guid requestId);
    void CancelContext(string contentKey);
}

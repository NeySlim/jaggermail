#nullable enable
using System;
using System.Collections.Generic;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.LocalAi;
using Wino.Core.Domain.Models.SemanticIndexing;
using Wino.Mail.Contracts.Content;

namespace Wino.Core.Domain.Models.Intelligence;

public sealed record WinoIntelligenceContext(
    string ContentKey,
    Guid LocalAccountId,
    Guid MailUniqueId,
    Guid FileId,
    string MessageId,
    string AccountAddress,
    MailProviderType ProviderType,
    bool IsSemanticIndexingEnabled,
    string Subject,
    string Sender,
    DateTimeOffset OccurredAtUtc,
    string Html,
    MailContentProjection? InferenceProjection = null,
    MailContentProjection? TranslationProjection = null,
    MailIntelligenceMetadata? IntelligenceMetadata = null);

public sealed record WinoIntelligenceSnapshot(
    bool IsVisible,
    bool IsSummaryAvailable,
    bool IsTranslateAvailable,
    bool IsProcessingAvailable,
    MailMessageIntelligenceState ProcessingState,
    MailIntelligenceMetadata? Metadata,
    string? CachedSummary)
{
    public static WinoIntelligenceSnapshot Hidden { get; } = new(
        false, false, false, false,
        MailMessageIntelligenceState.Unsupported, null, null);
}

/// <param name="RequiredTranslationModels">
/// Set instead of a value when a translation on this device needs models that are not installed: the languages, the
/// models and their total size, so the screen can ask the user. After the user agreed, call
/// <see cref="Interfaces.IWinoIntelligenceCoordinator.InstallTranslationModelsAsync"/>, then translate again.
/// </param>
/// <param name="IsTranslatedOnDevice">True when the translation was made on this device (also when it came from the cache).</param>
public sealed record WinoIntelligenceOperationResult<T>(
    Guid RequestId,
    string ContentKey,
    T? Value,
    bool IsCanceled,
    string? Error,
    string? Notice = null,
    LocalTranslationRequirement? RequiredTranslationModels = null,
    bool IsTranslatedOnDevice = false)
{
    /// <summary>A value came back. False when canceled, failed, or when models must be installed first.</summary>
    public bool IsSuccess => !IsCanceled && Error is null && RequiredTranslationModels is null;
}

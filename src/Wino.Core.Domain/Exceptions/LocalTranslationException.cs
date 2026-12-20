#nullable enable
using System;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Core.Domain.Exceptions;

/// <summary>A translation on this device failed. The message never holds mail text.</summary>
/// <param name="pair">The direction concerned, when one is.</param>
public sealed class LocalTranslationException(LocalTranslationError error, LocalTranslationPair? pair = null, Exception? innerException = null)
    : Exception($"Local translation failed: {error}{(pair is { } p ? $" ({p})" : string.Empty)}.", innerException)
{
    public LocalTranslationError Error { get; } = error;

    public LocalTranslationPair? Pair { get; } = pair;
}

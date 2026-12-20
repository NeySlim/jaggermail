using System;

namespace Wino.Core.Domain.Exceptions;

/// <summary>No AI provider is set up for the requested feature.</summary>
public sealed class IntelligenceNotConfiguredException() : Exception("No AI provider is set up.");

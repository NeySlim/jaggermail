using System;

namespace Wino.Core.Domain.Enums;

/// <summary>The AI features that can be served, each decided on its own so that every surface shows only what works.</summary>
[Flags]
public enum IntelligenceFeatures
{
    None = 0,

    /// <summary>A summary of the open message, written by the provider chosen for summary and rewrite.</summary>
    Summary = 1,
    Classification = 2,
    Assistant = 4,

    /// <summary>A translation of the open message, on this device or by the provider chosen for translation.</summary>
    Translation = 8,

    /// <summary>A rewrite of the draft, by the provider chosen for summary and rewrite.</summary>
    Rewrite = 16,
}

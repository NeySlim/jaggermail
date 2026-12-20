namespace Wino.Core.Domain.Models.Ai;

public static class DraftRewriteLimits
{
    /// <summary>The largest draft HTML a rewrite takes. A draft is checked before it is sent, so an oversized draft gets a clear error.</summary>
    public const int MaximumHtmlLength = 120_000;
}

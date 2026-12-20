#nullable enable
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Interfaces;

/// <summary>Which AI features the user's configured providers can serve. Changes go out as <see cref="Messaging.UI.IntelligenceAccessChanged"/>.</summary>
public interface IIntelligenceAccessService
{
    /// <summary>The last known features. Never does I/O.</summary>
    IntelligenceFeatures Available { get; }

    /// <summary>Whether every flag of <paramref name="feature"/> is available.</summary>
    bool IsAvailable(IntelligenceFeatures feature);

    Task<IntelligenceFeatures> RefreshAsync(CancellationToken cancellationToken = default);
}

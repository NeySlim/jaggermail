#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// Labels, priority and briefing for a batch of messages, through the provider chosen and agreed to for sorting. Throws
/// <see cref="Exceptions.IntelligenceNotConfiguredException"/> without one.
/// </summary>
public interface IMailClassifier
{
    /// <summary>
    /// Classifies the messages; briefing text is written in <paramref name="languageCode"/>. Every request counts toward
    /// the monthly ceiling before it is sent; a message that cannot be sent now is returned in
    /// <see cref="MailClassificationOutcome.Unsent"/>, one whose answer could not be used in neither list.
    /// </summary>
    Task<MailClassificationOutcome> ClassifyAsync(
        IReadOnlyList<MailClassificationInput> messages,
        string languageCode,
        CancellationToken cancellationToken = default);
}

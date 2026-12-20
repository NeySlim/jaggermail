#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.LocalAi;

namespace Wino.Core.Domain.Interfaces;

/// <summary>
/// The one to three sentences of a message worth reading first, copied word for word and found on this device; nothing
/// is generated and nothing leaves the device.
/// </summary>
public interface IKeySentenceService
{
    /// <summary>
    /// Zero to three sentences in the order of the message. Empty when the message is short, when nothing stands out,
    /// or when the local classifier marks it as junk or a newsletter. Runs off the calling thread.
    /// </summary>
    Task<IReadOnlyList<KeySentence>> ExtractAsync(KeySentenceRequest request, CancellationToken cancellationToken = default);
}

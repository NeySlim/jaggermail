#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Ai;
using Wino.Mail.Contracts.Content;

namespace Wino.Core.Domain.Interfaces;

/// <summary>The writing tools: summary, translation and rewrite. Summary and rewrite use the writing tools provider. Throws <see cref="Exceptions.IntelligenceNotConfiguredException"/> without a provider.</summary>
public interface IMailTextGenerator
{
    /// <summary>Summarizes the current message's text segments in <paramref name="languageCode"/>.</summary>
    Task<string> SummarizeAsync(IReadOnlyList<MailContentSegment> segments, string languageCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Translates each segment with the provider <paramref name="providerId"/> (the one chosen for translation, which may
    /// differ from the writing tools provider), keeping its id and the protected markers in its text.
    /// </summary>
    Task<MailTextTranslation> TranslateAsync(Guid providerId, IReadOnlyList<MailContentSegment> segments, string? sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default);

    /// <summary>Rewrites the author's own draft HTML in the given <see cref="Models.Ai.AiRewriteModeOption"/> mode.</summary>
    Task<string> RewriteAsync(string html, string mode, CancellationToken cancellationToken = default);
}

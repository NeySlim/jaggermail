#nullable enable
using Wino.Mail.Contracts.Content;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>A translation, and how many segments kept their original text because the model did not translate them.</summary>
public sealed record MailTextTranslation(MailTranslationResult Result, int UntranslatedSegments)
{
    public bool IsComplete => UntranslatedSegments == 0;
}

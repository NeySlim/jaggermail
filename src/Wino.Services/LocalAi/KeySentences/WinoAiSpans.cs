#nullable enable
using System.Collections.Generic;
using Wino.AI;

namespace Wino.Services.LocalAi.KeySentences;

/// <summary>Turns the insights the app already stores per message (dates, times, amounts, places, codes) into key spans.</summary>
internal static class WinoAiSpans
{
    public static IReadOnlyList<KeySpan> From(TextAnalysis? analysis, float minConfidence = 0.6f)
    {
        if (analysis is null)
            return [];

        var spans = new List<KeySpan>(analysis.Entities.Count);
        foreach (var entity in analysis.Entities)
        {
            KeySpanKind? kind = entity.Kind switch
            {
                EntityKind.Date or EntityKind.DateRange => KeySpanKind.Date,
                EntityKind.Time or EntityKind.TimeRange => KeySpanKind.Time,
                EntityKind.Amount => KeySpanKind.Amount,
                EntityKind.Location => KeySpanKind.Place,
                EntityKind.Code => KeySpanKind.Code,
                _ => null,
            };
            if (kind is { } value && entity.Confidence >= minConfidence && !string.IsNullOrWhiteSpace(entity.Text))
                spans.Add(new KeySpan(value, entity.Text));
        }

        return spans;
    }
}

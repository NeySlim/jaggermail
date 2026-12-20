#nullable enable
namespace Wino.Services.LocalAi.KeySentences;

internal enum KeySpanKind
{
    Date,
    Time,
    Amount,
    Place,
    Code,
}

/// <summary>A fact found in the mail by another analyser, located by its text.</summary>
internal readonly record struct KeySpan(KeySpanKind Kind, string Text);

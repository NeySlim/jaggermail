#nullable enable
using System;

namespace Wino.Core.Domain.Models.LocalAi;

/// <summary>The open message, for <see cref="Interfaces.IKeySentenceService"/>.</summary>
/// <param name="LocalAccountId">The account of the message, to read what the local classifier stored about it.</param>
/// <param name="MessageId">The remote id of the message, or null when it has none; then nothing stored is read.</param>
/// <param name="PlainText">The message body: plain text, or the rendered HTML of the reader (read through the content projection, current message only). Never logged.</param>
public sealed record KeySentenceRequest(Guid LocalAccountId, string? MessageId, string PlainText);

/// <summary>A sentence of the message, copied word for word (<paramref name="Text"/> is what a screen shows).</summary>
/// <param name="Start">Offset of its first character in <see cref="KeySentenceRequest.PlainText"/> when that is plain text; for HTML, in the text the service read, which no caller sees.</param>
/// <param name="End">Offset just after its last character, on the same text as <paramref name="Start"/>.</param>
public sealed record KeySentence(int Start, int End, string Text);

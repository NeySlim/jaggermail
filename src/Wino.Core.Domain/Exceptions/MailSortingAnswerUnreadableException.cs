#nullable enable
using System;

namespace Wino.Core.Domain.Exceptions;

/// <summary>The provider answered for a single message, but its answer for that message could not be read or was refused: the message stays unsorted. <see cref="Exception.Message"/> is the text to show.</summary>
public sealed class MailSortingAnswerUnreadableException(string message) : Exception(message);

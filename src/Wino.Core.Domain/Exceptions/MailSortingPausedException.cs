#nullable enable
using System;
using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Exceptions;

/// <summary>Sorting could not send the message: it is paused (for example at the monthly ceiling). <see cref="Exception.Message"/> is the text to show.</summary>
public sealed class MailSortingPausedException(MailSortingState state) : Exception(state.StatusText)
{
    public MailSortingState State { get; } = state;
}

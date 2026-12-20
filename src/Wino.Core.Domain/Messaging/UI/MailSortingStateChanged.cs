using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Messaging.UI;

/// <summary>The sorting provider, the agreement, the ceiling, this month's count or the pause state changed.</summary>
public sealed record MailSortingStateChanged(MailSortingState State) : UIMessageBase<MailSortingStateChanged>;

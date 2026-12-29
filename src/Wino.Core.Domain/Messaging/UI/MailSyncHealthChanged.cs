using System;
using Wino.Core.Domain.Models.Synchronization;

namespace Wino.Core.Domain.Messaging.UI;

/// <summary>A mail pass of the account succeeded or failed.</summary>
public record MailSyncHealthChanged(Guid AccountId, MailSyncHealth Health) : UIMessageBase<MailSyncHealthChanged>;

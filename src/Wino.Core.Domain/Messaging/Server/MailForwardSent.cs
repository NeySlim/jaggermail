#nullable enable
using System;

namespace Wino.Core.Domain.Messaging.Server;

/// <summary>A synchronizer ran the send of a forward draft; <paramref name="ForwardedMailUniqueId"/> is the mail the draft forwards. Sent through the default messenger.</summary>
public record MailForwardSent(Guid ForwardedMailUniqueId, Guid AccountId);
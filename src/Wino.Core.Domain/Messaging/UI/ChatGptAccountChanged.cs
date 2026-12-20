using Wino.Core.Domain.Models.Ai;

namespace Wino.Core.Domain.Messaging.UI;

/// <summary>The ChatGPT account of this device changed: signed in or out, consent, or a notice.</summary>
public sealed record ChatGptAccountChanged(ChatGptAccountState State);

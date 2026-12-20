using Wino.Core.Domain.Models.Intelligence;

namespace Wino.Core.Domain.Messaging.UI;

/// <summary>The assistant's provider, its completeness or the agreement changed.</summary>
public sealed record AssistantProviderStateChanged(AssistantProviderState State) : UIMessageBase<AssistantProviderStateChanged>;

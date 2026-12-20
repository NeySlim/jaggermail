using Wino.Core.Domain.Enums;

namespace Wino.Core.Domain.Messaging.UI;

public sealed record IntelligenceAccessChanged(IntelligenceFeatures Available) : UIMessageBase<IntelligenceAccessChanged>;

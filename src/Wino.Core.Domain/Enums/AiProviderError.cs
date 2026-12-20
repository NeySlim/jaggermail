namespace Wino.Core.Domain.Enums;

/// <summary>Why a request to an AI provider failed, in terms the user can act on.</summary>
public enum AiProviderError
{
    Unreachable,
    Unauthorized,
    ModelNotFound,
    RateLimited,
    OutOfCredit,
    Refused,
    TooLong,
    InvalidResponse,
    Failed,
}

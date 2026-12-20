namespace Wino.Core.Domain.Enums;

/// <summary>The protocol an AI provider speaks. Stored, so every value is explicit and never reused.</summary>
public enum AiProviderKind
{
    OpenAiCompatible = 0,
    Claude = 1,

    /// <summary>ChatGPT with the user's own ChatGPT plan ("Sign in with ChatGPT"), without an API key.</summary>
    ChatGpt = 2,
}

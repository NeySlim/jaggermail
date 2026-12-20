#nullable enable
using System;
using System.Collections.Immutable;
using System.Linq;

namespace Wino.Core.Domain.Models.Ai;

/// <summary>
/// A well-known service that speaks Chat Completions, offered when adding an OpenAI-compatible provider. A preset only
/// fills the name and address and says where the key comes from; it is never stored, and the user can still edit
/// everything. Addresses come from each service's own documentation (checked 18 December 2026).
/// </summary>
/// <param name="Id">Stable key, also the navigation parameter of the provider page.</param>
/// <param name="Name">The service's name, used as the provider's first name.</param>
/// <param name="Endpoint">The documented base address of its OpenAI-compatible API.</param>
/// <param name="Company">Who receives the mail text, for the notice.</param>
/// <param name="KeyPage">Where the user creates a key; null for a server on this computer.</param>
public sealed record AiProviderPreset(string Id, string Name, string Endpoint, string Company, string? KeyPage)
{
    /// <summary>A server on this computer: no key page, no cloud notice.</summary>
    public bool IsLocal => KeyPage is null;

    /// <summary>Whether a request needs a key. Local servers accept requests without one by default.</summary>
    public bool RequiresApiKey => !IsLocal;

    /// <summary>One line under the preset in the "Add a provider" list.</summary>
    public string Description => Id switch
    {
        AiProviderPresets.OpenAiId => Translator.AiProviders_PresetOpenAiDescription,
        AiProviderPresets.MistralId => Translator.AiProviders_PresetMistralDescription,
        AiProviderPresets.GeminiId => Translator.AiProviders_PresetGeminiDescription,
        AiProviderPresets.GrokId => Translator.AiProviders_PresetGrokDescription,
        AiProviderPresets.DeepSeekId => Translator.AiProviders_PresetDeepSeekDescription,
        AiProviderPresets.OpenRouterId => Translator.AiProviders_PresetOpenRouterDescription,
        _ => string.Format(Translator.AiProviders_PresetLocalDescription, Name),
    };

    /// <summary>What the provider page says before the user saves: who receives the mail text, the terms that apply, or that the server must run here.</summary>
    public string Notice => IsLocal
        ? string.Format(Translator.AiProvider_PresetLocalNotice, Name)
        : TermsNote is { Length: > 0 } terms
            ? string.Format(Translator.AiProvider_PresetCloudNotice, Company) + " " + terms
            : string.Format(Translator.AiProvider_PresetCloudNotice, Company);

    /// <summary>
    /// The service's terms on who may use its API, when they exclude personal use (Mistral and Gemini). Sources:
    /// branding/jaggermail/PLAN-IA.md.
    /// </summary>
    public string? TermsNote => Id switch
    {
        AiProviderPresets.MistralId => Translator.AiProvider_PresetTermsMistral,
        AiProviderPresets.GeminiId => Translator.AiProvider_PresetTermsGemini,
        _ => null,
    };

    /// <summary>The link that opens <see cref="KeyPage"/>.</summary>
    public string KeyPageLinkText => string.Format(Translator.AiProvider_PresetKeyLink, Company);
}

/// <summary>The presets the "Add a provider" list offers, in their display order.</summary>
public static class AiProviderPresets
{
    public const string OpenAiId = "openai";
    public const string MistralId = "mistral";
    public const string GeminiId = "gemini";
    public const string GrokId = "grok";
    public const string DeepSeekId = "deepseek";
    public const string OpenRouterId = "openrouter";
    public const string OllamaId = "ollama";
    public const string LmStudioId = "lmstudio";
    public const string LlamaCppId = "llamacpp";

    // https://developers.openai.com/api/reference/resources/chat: POST https://api.openai.com/v1/chat/completions, Bearer key.
    public static AiProviderPreset OpenAi { get; } = new(OpenAiId, "OpenAI", "https://api.openai.com/v1", "OpenAI", "https://platform.openai.com/api-keys");

    // https://docs.mistral.ai/inference/quickstarts/send-your-first-request: https://api.mistral.ai/v1/chat/completions, Bearer key.
    public static AiProviderPreset Mistral { get; } = new(MistralId, "Mistral", "https://api.mistral.ai/v1", "Mistral AI", "https://console.mistral.ai/api-keys");

    // https://aistudio.google.com/docs/openai: base https://generativelanguage.googleapis.com/v1beta/openai/, Bearer key, GET .../openai/models.
    public static AiProviderPreset Gemini { get; } = new(GeminiId, "Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/", "Google", "https://aistudio.google.com/apikey");

    // https://docs.grok.com/developers/quickstart: base https://api.grok.com/v1, Bearer key, keys at console.x.ai.
    public static AiProviderPreset Grok { get; } = new(GrokId, "Grok", "https://api.grok.com/v1", "xAI", "https://console.x.ai/team/default/api-keys");

    // https://api-docs.deepseek.com/: base https://api.deepseek.com, POST /chat/completions, GET /models, Bearer key.
    public static AiProviderPreset DeepSeek { get; } = new(DeepSeekId, "DeepSeek", "https://api.deepseek.com", "DeepSeek", "https://platform.deepseek.com/api_keys");

    // https://openrouter.ai/docs/quickstart: base https://openrouter.ai/api/v1, Bearer key, keys at https://openrouter.ai/keys.
    public static AiProviderPreset OpenRouter { get; } = new(OpenRouterId, "OpenRouter", "https://openrouter.ai/api/v1", "OpenRouter", "https://openrouter.ai/keys");

    // https://docs.ollama.com/api/openai-compatibility: base http://localhost:11434/v1/.
    public static AiProviderPreset Ollama { get; } = new(OllamaId, "Ollama", "http://localhost:11434/v1", "Ollama", null);

    // https://lmstudio.ai/docs/developer/openai-compat: base http://localhost:1234/v1.
    public static AiProviderPreset LmStudio { get; } = new(LmStudioId, "LM Studio", "http://localhost:1234/v1", "LM Studio", null);

    // llama.cpp tools/server/README.md: llama-server listens on 127.0.0.1:9931 by default; base http://localhost:9931/v1.
    public static AiProviderPreset LlamaCpp { get; } = new(LlamaCppId, "llama.cpp", "http://localhost:9931/v1", "llama.cpp", null);

    /// <summary>
    /// The offered presets: cloud services by key, then servers on this computer. To offer another one, add its entry
    /// here and its description string.
    /// </summary>
    public static ImmutableArray<AiProviderPreset> All { get; } = [OpenAi, Mistral, Gemini, Grok, DeepSeek, OpenRouter, Ollama, LmStudio, LlamaCpp];

    /// <summary>
    /// True when <paramref name="endpoint"/> is a preset's documented base address (same origin and path). Such an
    /// address is used as written: Gemini and DeepSeek document a base without "/v1".
    /// </summary>
    public static bool IsDocumentedBase(Uri endpoint)
        => All.Any(preset => Uri.TryCreate(preset.Endpoint, UriKind.Absolute, out var documented) &&
                             AiProviderDefaults.IsSameOrigin(preset.Endpoint, endpoint.OriginalString) &&
                             string.Equals(documented.AbsolutePath.TrimEnd('/'), endpoint.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    public static AiProviderPreset? Find(string? id)
        => id is null ? null : All.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.Ordinal));

    /// <summary>The cloud preset a saved provider's address belongs to (same scheme, host and port), so its notice still shows when editing.</summary>
    public static AiProviderPreset? MatchCloud(string? endpoint)
        => All.FirstOrDefault(preset => !preset.IsLocal && AiProviderDefaults.IsSameOrigin(preset.Endpoint, endpoint));
}

namespace Wino.Core.Domain.Enums;

/// <summary>What else the user needs to know about an <see cref="AiProviderError"/> to act on it.</summary>
public enum AiProviderErrorDetail
{
    None,
    TimedOut,
    Redirected,

    /// <summary>A thinking model spent the whole output limit on reasoning and wrote no answer.</summary>
    ReasoningOnly,

    /// <summary>The draft is over what this app sends to the provider in one rewrite request; nothing was sent.</summary>
    DraftLimit,

    /// <summary>The rewrite changed, added or removed a link or an image, so it was not used.</summary>
    RewriteChangedLinks,

    /// <summary>The rewrite left out a large part of the draft, so it was not used.</summary>
    RewriteIncomplete,

    /// <summary>The rewrite is in another language than the draft, so it was not used.</summary>
    RewriteLanguageChanged,

    /// <summary>No part of the translation came back in the requested format.</summary>
    TranslationFormat,

    /// <summary>ChatGPT: this device is not signed in any more (signed out, or the sign-in was revoked or expired).</summary>
    ChatGptSignedOut,

    /// <summary>ChatGPT: the usage limit of the user's plan is reached. The answer is Manage usage, never another provider.</summary>
    ChatGptUsageLimit,

    /// <summary>ChatGPT: using the plan in this app is not available for this account, or not right now.</summary>
    ChatGptPlanUnavailable,

    /// <summary>ChatGPT: the account offers no model this app can use.</summary>
    ChatGptNoModel,

    /// <summary>ChatGPT: the user has not agreed yet to what is sent to OpenAI; nothing was sent.</summary>
    ChatGptConsentRequired,

    /// <summary>ChatGPT: the plan route does not accept something in the request (model, input or option).</summary>
    ChatGptUnsupportedRequest,
}

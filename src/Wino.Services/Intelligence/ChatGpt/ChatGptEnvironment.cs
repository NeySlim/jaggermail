#nullable enable
using System;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// Where the ChatGPT sign-in and API live. The app uses <see cref="Production"/> only; another value reaches
/// <see cref="ChatGptAccountService"/> through its internal constructor, which no setting or configuration can reach.
/// </summary>
internal sealed record ChatGptEnvironment(string Issuer, Uri ApiBase, TimeSpan SignInTimeout, int PreferredLoopbackPort)
{
    /// <summary>The <c>resource</c> every authorization, code exchange and refresh names, whatever the environment.</summary>
    public const string Resource = "https://api.openai.com/v1";

    public static ChatGptEnvironment Production { get; } = new(
        "https://auth.openai.com",
        new Uri("https://api.openai.com/v1/"),
        TimeSpan.FromMinutes(10),
        1455);

    public Uri DiscoveryUri => new(Issuer.TrimEnd('/') + "/.well-known/openid-configuration");
}

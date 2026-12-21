using Wino.Core.Domain.Models.Authentication;
using Wino.Core.Domain.Translations;

namespace Wino.Core.Domain.Interfaces;

public interface IAuthenticatorConfig
{
    string ApplicationDisplayName => ForkBranding.Mail;
    string OutlookAuthenticatorClientId { get; }
    string[] GetOutlookScopes(ProviderAuthorizationRequest request);
    string GmailAuthenticatorClientId { get; }
    string[] GetGmailScopes(ProviderAuthorizationRequest request);
    string GmailTokenStoreIdentifier { get; }
    string GmailTokenStorePath { get; }
}

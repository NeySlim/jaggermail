#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
using Wino.Core.Domain.Interfaces;

namespace Wino.Services.Intelligence;

/// <summary>The API key of each AI provider, one secure item per provider, never in the configuration or the backup.</summary>
public sealed class AiProviderKeyStore(ISecureItemStore store)
{
    // Names stored items of installed apps: never change it.
    private const string Scope = "ai-provider-api-key";

    public string? Read(Guid providerId)
    {
        var bytes = store.Read(Scope, Account(providerId));
        if (bytes is null)
            return null;

        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void Write(Guid providerId, string apiKey)
    {
        var bytes = Encoding.UTF8.GetBytes(apiKey);
        try
        {
            store.Write(Scope, Account(providerId), bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void Delete(Guid providerId) => store.Delete(Scope, Account(providerId));

    private static string Account(Guid providerId) => providerId.ToString("D");
}

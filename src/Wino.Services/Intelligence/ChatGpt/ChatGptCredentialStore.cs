#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;

namespace Wino.Services.Intelligence.ChatGpt;

/// <summary>
/// The ChatGPT items of <see cref="ISecureItemStore"/>: the host id of this installation, the account with its issued
/// client id and tokens (no token after a sign-out), and an app registration whose sign-in did not complete. Nothing of it goes into the configuration, a log or
/// a backup.
/// </summary>
internal sealed class ChatGptCredentialStore(ISecureItemStore store)
{
    // Names stored items of installed apps: never change them.
    private const string Scope = "chatgpt-account";
    private const string HostIdAccount = "host-id";
    private const string CredentialAccount = "credential";
    private const string RegistrationAccount = "registration";
    private const string HostIdPrefix = "urn:uuid:";

    /// <summary>Created once per installation and kept across sign-outs; an opaque value, not a secret.</summary>
    public string GetOrCreateHostId()
    {
        if (ReadText(HostIdAccount) is { } existing && IsHostId(existing))
            return existing;

        var created = HostIdPrefix + Guid.NewGuid().ToString("D");
        var bytes = Encoding.UTF8.GetBytes(created);
        if (store.TryAdd(Scope, HostIdAccount, bytes))
            return created;

        if (ReadText(HostIdAccount) is { } other && IsHostId(other))
            return other;

        store.Write(Scope, HostIdAccount, bytes, SecureItemAccess.ThisDeviceOnlyAfterFirstUnlock);
        return created;
    }

    public ChatGptCredential? ReadCredential()
    {
        var bytes = store.Read(Scope, CredentialAccount);
        if (bytes is null)
            return null;

        try
        {
            return JsonSerializer.Deserialize(bytes, ChatGptJsonContext.Default.ChatGptCredential);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>One write replaces the whole account, so tokens, expiry and scopes never mix two refreshes.</summary>
    public void WriteCredential(ChatGptCredential credential)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(credential, ChatGptJsonContext.Default.ChatGptCredential);
        try
        {
            store.Write(Scope, CredentialAccount, bytes, SecureItemAccess.ThisDeviceOnlyAfterFirstUnlock);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void DeleteCredential() => store.Delete(Scope, CredentialAccount);

    public string? ReadRegistration() => ReadText(RegistrationAccount) is { Length: > 0 } clientId && ChatGptClientId.IsIssued(clientId) ? clientId : null;

    public void WriteRegistration(string clientId)
        => store.Write(Scope, RegistrationAccount, Encoding.UTF8.GetBytes(clientId), SecureItemAccess.ThisDeviceOnlyAfterFirstUnlock);

    public void DeleteRegistration() => store.Delete(Scope, RegistrationAccount);

    private string? ReadText(string account)
    {
        var bytes = store.Read(Scope, account);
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

    private static bool IsHostId(string value)
        => value.StartsWith(HostIdPrefix, StringComparison.Ordinal) && Guid.TryParseExact(value[HostIdPrefix.Length..], "D", out _);
}

internal static class ChatGptClientId
{
    /// <summary>The client id of the first sign-in, which OpenAI replaces with the id it issues for this app registration.</summary>
    public const string Dynamic = "dynamic_agent_client";

    public static bool IsIssued(string? clientId)
    {
        if (string.IsNullOrEmpty(clientId) || clientId.Length > 200 || clientId == Dynamic)
            return false;

        foreach (var c in clientId)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                return false;
        }

        return true;
    }
}

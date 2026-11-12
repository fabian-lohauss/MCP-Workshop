using System.ComponentModel;
using System.Management.Automation;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace WcmMcp;

public enum CredentialKind
{
    Generic,
    DomainPassword
}

public sealed record CredentialReadResult(
    string Target, CredentialKind Kind, bool Found, string? UserName = null, string? Secret = null);

public sealed record CredentialWriteResult(string Target, CredentialKind Kind, bool Written);

public sealed record SecretReadResult(string Name, bool Found, string? Secret = null);

public sealed record SecretWriteResult(string Name, bool Written);

public sealed record SecretDeleteResult(string Name, bool Deleted);

[McpServerToolType]
public sealed class CredentialTools
{
    private const string SecretPrefix = "WCM-MCP:Secret:";
    private static readonly object WriteLock = new();

    [McpServerTool(Name = "create_secret", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a named secret with a locally generated cryptographically random 32-character value. Requires only a logical name, not a username. Stores a Generic credential under WCM-MCP:Secret: and rejects existing targets. Returns only name and written, never the secret. Does not create a Web Credential or change an external service password.")]
    public SecretWriteResult CreateSecret(
        [Description("Logical secret name, without the internal WCM-MCP:Secret: prefix.")] string name)
    {
        var result = CreateRandomCredential(GetSecretTarget(name), "WCM-MCP");
        return new(name, result.Written);
    }

    [McpServerTool(Name = "list_secrets", ReadOnly = true, OpenWorld = false)]
    [Description("List logical secret names in the WCM-MCP:Secret: namespace, sorted without the internal prefix. Returns names only, never usernames or secret values. The namespace is a convention, not proof of ownership or a security boundary.")]
    public string[] ListSecrets()
    {
        return ListCredentials()
            .Where(target => target.StartsWith(SecretPrefix, StringComparison.OrdinalIgnoreCase)
                && target.Length > SecretPrefix.Length)
            .Select(target => target[SecretPrefix.Length..])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    [McpServerTool(Name = "read_secret", ReadOnly = true, OpenWorld = false)]
    [Description("Read a named secret from the WCM-MCP:Secret: namespace. Returns name, found, and plaintext secret to the agent; missing names return found false and a null secret. Never falls back to an unprefixed credential. No username or internal target is returned.")]
    public SecretReadResult ReadSecret(
        [Description("Logical secret name, without the internal WCM-MCP:Secret: prefix.")] string name)
    {
        var result = ReadCredential(GetSecretTarget(name));
        return new(name, result.Found, result.Secret);
    }

    [McpServerTool(Name = "delete_secret", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Delete a named secret's Generic credential from the WCM-MCP:Secret: namespace without reading its value. Returns name and deleted: true when removed, false when missing. Other Windows failures are tool errors. Never deletes an unprefixed credential or changes an external service password.")]
    public SecretDeleteResult DeleteSecret(
        [Description("Logical secret name to delete, without the internal WCM-MCP:Secret: prefix.")] string name)
    {
        var target = GetSecretTarget(name);
        try
        {
            lock (WriteLock)
            {
                return new(name, WindowsCredentialManager.DeleteCredential(target));
            }
        }
        catch (Win32Exception exception)
        {
            throw new McpException($"Windows secret deletion failed (Win32 error {exception.NativeErrorCode}).");
        }
    }

    [McpServerTool(Name = "list_credentials", ReadOnly = true, OpenWorld = false)]
    [Description("List distinct credential target names visible to the current Windows user. Returns only exact names in sorted order, never usernames or secrets. Some listed credential types cannot be read or written by this server.")]
    public string[] ListCredentials()
    {
        try
        {
            return WindowsCredentialManager.ListCredentialNames();
        }
        catch (Win32Exception exception)
        {
            throw new McpException($"Windows credential listing failed (Win32 error {exception.NativeErrorCode}).");
        }
        catch (InvalidOperationException exception)
        {
            throw new McpException(exception.Message);
        }
    }

    [McpServerTool(Name = "read_credential", ReadOnly = true, OpenWorld = false)]
    [Description("Read a UTF-16 text secret from Windows Credential Manager by exact target. Returns the plaintext secret to the agent. Domain passwords may not be readable. No target prefix is added.")]
    public CredentialReadResult ReadCredential(
        [Description("Exact credential target, including ps: for credentials created by the PowerShell module.")] string target,
        [Description("Generic (default) or DomainPassword.")] CredentialKind kind = CredentialKind.Generic)
    {
        Validate(target, kind);
        try
        {
            var credential = kind == CredentialKind.Generic
                ? WindowsCredentialManager.ReadCredential(target)
                : WindowsCredentialManager.ReadDomainPasswordCredential(target);
            if (credential is null)
            {
                return new(target, kind, false);
            }

            using (credential.Password)
            {
                var pointer = Marshal.SecureStringToGlobalAllocUnicode(credential.Password);
                try
                {
                    // Length-aware conversion preserves embedded NUL characters.
                    return new(target, kind, true, credential.UserName,
                        Marshal.PtrToStringUni(pointer, credential.Password.Length));
                }
                finally
                {
                    Marshal.ZeroFreeGlobalAllocUnicode(pointer);
                }
            }
        }
        catch (Win32Exception exception)
        {
            throw new McpException($"Windows credential read failed (Win32 error {exception.NativeErrorCode}).");
        }
        catch (InvalidOperationException exception)
        {
            throw new McpException(exception.Message);
        }
    }

    [McpServerTool(Name = "write_credential", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Create or overwrite a Windows credential by exact target. Generic credentials persist for the current Windows user on this computer; domain passwords use enterprise persistence. Does not echo the secret. No target prefix is added.")]
    public CredentialWriteResult WriteCredential(
        [Description("Exact target to create or overwrite.")] string target,
        [Description("Credential username.")] string userName,
        [Description("Plaintext secret, at most 1280 UTF-16 code units; an empty secret is allowed.")] string secret,
        [Description("Generic (default) or DomainPassword.")] CredentialKind kind = CredentialKind.Generic)
    {
        Validate(target, kind);
        ValidateUserName(userName);
        if (secret is null || secret.Length > 1280)
        {
            throw new McpException("The secret is required and must not exceed 2560 bytes of UTF-16 text.");
        }

        using var password = new SecureString();
        foreach (var character in secret)
        {
            password.AppendChar(character);
        }
        password.MakeReadOnly();
        var credential = new PSCredential(userName, password);
        try
        {
            lock (WriteLock)
            {
                if (kind == CredentialKind.Generic)
                {
                    WindowsCredentialManager.WriteCredentialOrThrow(target, credential);
                }
                else
                {
                    WindowsCredentialManager.WriteDomainPasswordCredential(target, credential);
                }
            }
            return new(target, kind, true);
        }
        catch (Win32Exception exception)
        {
            throw new McpException($"Windows credential write failed (Win32 error {exception.NativeErrorCode}).");
        }
    }

    [McpServerTool(Name = "create_random_credential", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a new Windows credential with a cryptographically random 32-character secret generated locally. Rejects existing target names of any credential type without reading their secrets. Returns only target, kind, and written; never returns the secret. No target prefix is added.")]
    public CredentialWriteResult CreateRandomCredential(
        [Description("Exact new credential target; an existing name is rejected.")] string target,
        [Description("Credential username.")] string userName,
        [Description("Generic (default) or DomainPassword.")] CredentialKind kind = CredentialKind.Generic)
    {
        Validate(target, kind);
        ValidateUserName(userName);
        lock (WriteLock)
        {
            if (ListCredentials().Contains(target, StringComparer.OrdinalIgnoreCase))
            {
                throw new McpException("The credential target already exists; it was not changed.");
            }

            string secret;
            do
            {
                secret = RandomNumberGenerator.GetString(
                    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_", 32);
            }
            while (!secret.Any(char.IsAsciiLetterUpper)
                || !secret.Any(char.IsAsciiLetterLower)
                || !secret.Any(char.IsAsciiDigit));
            return WriteCredential(target, userName, secret, kind);
        }
    }

    private static string GetSecretTarget(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
        {
            throw new McpException("A nonempty secret name without NUL characters is required.");
        }
        return SecretPrefix + name;
    }

    private static void ValidateUserName(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName) || userName.Contains('\0'))
        {
            throw new McpException("A nonempty username without NUL characters is required.");
        }
    }

    private static void Validate(string target, CredentialKind kind)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Contains('\0'))
        {
            throw new McpException("A nonempty exact target without NUL characters is required.");
        }
        if (!Enum.IsDefined(kind))
        {
            throw new McpException("Credential kind must be Generic or DomainPassword.");
        }
    }
}

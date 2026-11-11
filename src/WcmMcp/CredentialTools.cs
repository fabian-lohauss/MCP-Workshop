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

[McpServerToolType]
public sealed class CredentialTools
{
    private static readonly object WriteLock = new();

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

            var secret = RandomNumberGenerator.GetString(
                "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_", 32);
            return WriteCredential(target, userName, secret, kind);
        }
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

using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Management.Automation;

/// <summary>
/// Provides methods to read and write credentials to the Windows Credential Manager.
/// </summary>
public sealed class WindowsCredentialInfo
{
    /// <summary>
    /// Gets or sets the Windows Credential Manager target name.
    /// </summary>
    public string Target { get; set; }

    /// <summary>
    /// Gets or sets the credential user name.
    /// </summary>
    public string UserName { get; set; }

    /// <summary>
    /// Gets or sets the Windows Credential Manager credential type name.
    /// </summary>
    public string CredentialType { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the password blob was returned by Windows.
    /// </summary>
    public bool PasswordReadable { get; set; }

    /// <summary>
    /// Gets or sets the credential last-written timestamp.
    /// </summary>
    public DateTimeOffset LastWritten { get; set; }
}

public static partial class WindowsCredentialManager
{
    private const int ErrorNotFound = 1168;

    private static DateTimeOffset ConvertFileTime(System.Runtime.InteropServices.ComTypes.FILETIME fileTime)
    {
        long value = ((long)fileTime.dwHighDateTime << 32) + (uint)fileTime.dwLowDateTime;
        return new DateTimeOffset(DateTime.FromFileTimeUtc(value));
    }

    private static PSCredential ReadCredential(string target, NativeMethods.CRED_TYPE type)
    {
        ValidateTarget(target);
        var credential = new NativeMethods.CREDENTIAL();
        IntPtr credPointer = IntPtr.Zero;

        try
        {
            bool read = NativeMethods.CredRead(target, type, 0, out credPointer);
            if (read)
            {
                credential = (NativeMethods.CREDENTIAL)Marshal.PtrToStructure(credPointer, typeof(NativeMethods.CREDENTIAL));
                if (type == NativeMethods.CRED_TYPE.DOMAIN_PASSWORD && credential.CredentialBlobSize == 0)
                {
                    throw new InvalidOperationException("Windows did not expose the domain-password secret.");
                }
                if (credential.CredentialBlobSize % 2 != 0)
                {
                    throw new InvalidOperationException("The credential blob is not a UTF-16 text secret.");
                }
                int charCount = (int)credential.CredentialBlobSize / 2;
                var securePassword = new SecureString();

                if (credential.CredentialBlob != IntPtr.Zero && charCount > 0)
                {
                    for (int i = 0; i < charCount; i++)
                    {
                        securePassword.AppendChar((char)Marshal.ReadInt16(credential.CredentialBlob, i * 2));
                    }
                }

                securePassword.MakeReadOnly();
                return new PSCredential(credential.UserName, securePassword);
            }
            int errorCode = Marshal.GetLastWin32Error();
            if (errorCode != ErrorNotFound)
            {
                throw new Win32Exception(errorCode, "Failed to read the Windows credential.");
            }
        }
        finally
        {
            if (credPointer != IntPtr.Zero)
            {
                NativeMethods.CredFree(credPointer);
            }
        }

        return null;
    }

    /// <summary>
    /// Reads a credential from the Windows Credential Manager for the specified target.
    /// </summary>
    /// <param name="target">The name of the credential to read.</param>
    /// <returns>A PSCredential containing the credential information, or null if not found.</returns>
    public static PSCredential ReadCredential(string target)
    {
        return ReadCredential(target, NativeMethods.CRED_TYPE.GENERIC);
    }

    /// <summary>
    /// Reads a domain-password credential from the Windows Credential Manager for the specified target.
    /// </summary>
    /// <param name="target">The exact Windows credential target name.</param>
    /// <returns>A PSCredential containing the credential information, or null if not found.</returns>
    public static PSCredential ReadDomainPasswordCredential(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("A credential target is required.", nameof(target));
        }

        return ReadCredential(target, NativeMethods.CRED_TYPE.DOMAIN_PASSWORD);
    }

    /// <summary>
    /// Gets domain-password credential metadata from the Windows Credential Manager for the specified target.
    /// </summary>
    /// <param name="target">The exact Windows credential target name.</param>
    /// <returns>Credential metadata, or null if not found.</returns>
    public static WindowsCredentialInfo GetDomainPasswordCredential(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("A credential target is required.", nameof(target));
        }

        IntPtr credPointer = IntPtr.Zero;
        try
        {
            bool read = NativeMethods.CredRead(target, NativeMethods.CRED_TYPE.DOMAIN_PASSWORD, 0, out credPointer);
            if (!read)
            {
                return null;
            }

            var credential = (NativeMethods.CREDENTIAL)Marshal.PtrToStructure(credPointer, typeof(NativeMethods.CREDENTIAL));
            return new WindowsCredentialInfo
            {
                Target = credential.TargetName,
                UserName = credential.UserName,
                CredentialType = "DomainPassword",
                PasswordReadable = credential.CredentialBlob != IntPtr.Zero && credential.CredentialBlobSize > 0,
                LastWritten = ConvertFileTime(credential.LastWritten)
            };
        }
        finally
        {
            if (credPointer != IntPtr.Zero)
            {
                NativeMethods.CredFree(credPointer);
            }
        }
    }

    /// <summary>
    /// Writes a credential to the Windows Credential Manager for the specified target and username.
    /// </summary>
    /// <param name="target">The name of the credential to write.</param>
    /// <param name="credential">The PSCredential containing the credential information.</param>
    /// <returns>True if the credential was written successfully; otherwise, false.</returns>
    public static bool WriteCredential(string target, PSCredential credential)
    {
        try
        {
            WriteCredentialOrThrow(target, credential);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes a generic credential, throwing a Win32Exception when Windows rejects it.
    /// </summary>
    /// <param name="target">The exact credential target name.</param>
    /// <param name="credential">The credential to persist.</param>
    public static void WriteCredentialOrThrow(string target, PSCredential credential)
    {
        WriteCredentialCore(target, credential, NativeMethods.CRED_TYPE.GENERIC, NativeMethods.CRED_PERSIST.LOCAL_MACHINE);
    }

    /// <summary>
    /// Writes or replaces a domain-password credential for the specified target.
    /// </summary>
    /// <param name="target">The exact Windows credential target name.</param>
    /// <param name="credential">The credential to persist.</param>
    public static void WriteDomainPasswordCredential(string target, PSCredential credential)
    {
        WriteCredentialCore(target, credential, NativeMethods.CRED_TYPE.DOMAIN_PASSWORD, NativeMethods.CRED_PERSIST.ENTERPRISE);
    }

    private static void ValidateTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("A nonempty credential target without NUL characters is required.", nameof(target));
        }
    }

    private static void WriteCredentialCore(string target, PSCredential credential, NativeMethods.CRED_TYPE type, NativeMethods.CRED_PERSIST persist)
    {
        ValidateTarget(target);
        if (credential == null)
        {
            throw new ArgumentNullException(nameof(credential));
        }
        if (credential.UserName.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("The username must not contain NUL characters.", nameof(credential));
        }
        if (credential.Password.Length > 1280)
        {
            throw new ArgumentException("The secret must not exceed 2560 bytes of UTF-16 text.", nameof(credential));
        }

        IntPtr credentialBlobPointer = IntPtr.Zero;
        try
        {
            credentialBlobPointer = Marshal.SecureStringToCoTaskMemUnicode(credential.Password);
            var nativeCredential = new NativeMethods.CREDENTIAL
            {
                TargetName = target,
                UserName = credential.UserName,
                CredentialBlob = credentialBlobPointer,
                CredentialBlobSize = (uint)(credential.Password.Length * 2),
                Type = type,
                Persist = (uint)persist
            };

            if (!NativeMethods.CredWrite(ref nativeCredential, 0))
            {
                int errorCode = Marshal.GetLastWin32Error();
                throw new Win32Exception(errorCode, "Failed to write the Windows credential.");
            }
        }
        finally
        {
            if (credentialBlobPointer != IntPtr.Zero)
            {
                Marshal.ZeroFreeCoTaskMemUnicode(credentialBlobPointer);
            }
        }
    }

    /// <summary>
    /// Deletes a generic credential for the specified target.
    /// </summary>
    /// <param name="target">The exact Windows credential target name.</param>
    /// <returns>True when deleted; false when no matching credential exists.</returns>
    public static bool DeleteCredential(string target)
    {
        ValidateTarget(target);
        return DeleteCredentialCore(target, NativeMethods.CRED_TYPE.GENERIC);
    }

    /// <summary>
    /// Deletes a domain-password credential for the specified target.
    /// </summary>
    /// <param name="target">The exact Windows credential target name.</param>
    /// <returns>True when deleted; false when no matching credential exists.</returns>
    public static bool DeleteDomainPasswordCredential(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("A credential target is required.", nameof(target));
        }

        return DeleteCredentialCore(target, NativeMethods.CRED_TYPE.DOMAIN_PASSWORD);
    }

    private static bool DeleteCredentialCore(string target, NativeMethods.CRED_TYPE type)
    {
        if (NativeMethods.CredDelete(target, type, 0))
        {
            return true;
        }

        int errorCode = Marshal.GetLastWin32Error();
        if (errorCode == ErrorNotFound)
        {
            return false;
        }

        throw new Win32Exception(errorCode, "Failed to delete the Windows credential.");
    }
}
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
        var credential = new NativeMethods.CREDENTIAL();
        IntPtr credPointer = IntPtr.Zero;

        try
        {
            bool read = NativeMethods.CredRead(target, type, 0, out credPointer);
            if (read)
            {
                credential = (NativeMethods.CREDENTIAL)Marshal.PtrToStructure(credPointer, typeof(NativeMethods.CREDENTIAL));
                int charCount = (int)credential.CredentialBlobSize / 2;
                var securePassword = new SecureString();

                if (credential.CredentialBlob != IntPtr.Zero && charCount > 0)
                {
                    // Use Marshal.PtrToStringUni to convert unmanaged memory to string
                    string password = Marshal.PtrToStringUni(credential.CredentialBlob, charCount);
                    if (password != null)
                    {
                        foreach (char c in password)
                        {
                            securePassword.AppendChar(c);
                        }
                    }
                }

                securePassword.MakeReadOnly();
                return new PSCredential(credential.UserName, securePassword);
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
        IntPtr passwordPtr = IntPtr.Zero;
        string plainPassword = null;

        try
        {
            // Convert SecureString to plain text
            passwordPtr = Marshal.SecureStringToGlobalAllocUnicode(credential.Password);
            plainPassword = Marshal.PtrToStringUni(passwordPtr);

            IntPtr credentialBlobPtr = Marshal.StringToCoTaskMemUni(plainPassword);
            try
            {
                var NativeCredential = new NativeMethods.CREDENTIAL
                {
                    TargetName = target,
                    UserName = credential.UserName,
                    CredentialBlob = credentialBlobPtr,
                    CredentialBlobSize = (uint)(plainPassword.Length * 2),
                    Type = NativeMethods.CRED_TYPE.GENERIC,
                    Persist = 2
                };

                return NativeMethods.CredWrite(ref NativeCredential, 0);
            }
            finally
            {
                // Free allocated unmanaged string
                Marshal.FreeCoTaskMem(credentialBlobPtr);
            }
        }
        finally
        {
            if (passwordPtr != IntPtr.Zero)
            {
                // Zero out and free the unmanaged copy of SecureString
                Marshal.ZeroFreeGlobalAllocUnicode(passwordPtr);
            }

            if (plainPassword != null)
            {
                // Overwrite managed clear text string as best effort
                // (strings are immutable in .NET, so this doesn’t guarantee wiping from memory)
                // Better just let GC handle it.
                plainPassword = null;
            }
        }
    }

    /// <summary>
    /// Writes or replaces a domain-password credential for the specified target.
    /// </summary>
    /// <param name="target">The exact Windows credential target name.</param>
    /// <param name="credential">The credential to persist.</param>
    public static void WriteDomainPasswordCredential(string target, PSCredential credential)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("A credential target is required.", nameof(target));
        }
        if (credential == null)
        {
            throw new ArgumentNullException(nameof(credential));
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
                Type = NativeMethods.CRED_TYPE.DOMAIN_PASSWORD,
                Persist = (uint)NativeMethods.CRED_PERSIST.ENTERPRISE
            };

            if (!NativeMethods.CredWrite(ref nativeCredential, 0))
            {
                int errorCode = Marshal.GetLastWin32Error();
                throw new Win32Exception(errorCode, $"Failed to write the domain-password credential for target '{target}'.");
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

        if (NativeMethods.CredDelete(target, NativeMethods.CRED_TYPE.DOMAIN_PASSWORD, 0))
        {
            return true;
        }

        int errorCode = Marshal.GetLastWin32Error();
        if (errorCode == ErrorNotFound)
        {
            return false;
        }

        throw new Win32Exception(errorCode, $"Failed to delete the domain-password credential for target '{target}'.");
    }
}
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static partial class WindowsCredentialManager
{
    /// <summary>
    /// Lists distinct credential target names visible to the current Windows user.
    /// No usernames or credential blobs are copied into managed memory.
    /// </summary>
    /// <returns>Exact target names in ordinal order, or an empty array when none exist.</returns>
    public static string[] ListCredentialNames()
    {
        IntPtr credentials = IntPtr.Zero;
        try
        {
            if (!NativeMethods.CredEnumerate(null, 0, out uint count, out credentials))
            {
                int errorCode = Marshal.GetLastWin32Error();
                if (errorCode == ErrorNotFound)
                {
                    return Array.Empty<string>();
                }
                throw new Win32Exception(errorCode, "Failed to list Windows credential names.");
            }

            var names = new SortedSet<string>(StringComparer.Ordinal);
            int targetOffset = Marshal.OffsetOf(typeof(NativeMethods.CREDENTIAL),
                nameof(NativeMethods.CREDENTIAL.TargetName)).ToInt32();
            for (uint i = 0; i < count; i++)
            {
                IntPtr credential = Marshal.ReadIntPtr(credentials, checked((int)i * IntPtr.Size));
                IntPtr targetPointer = Marshal.ReadIntPtr(credential, targetOffset);
                string target = Marshal.PtrToStringUni(targetPointer);
                if (target == null)
                {
                    throw new InvalidOperationException("Windows returned a credential without a target name.");
                }
                names.Add(target);
            }

            var result = new string[names.Count];
            names.CopyTo(result);
            return result;
        }
        finally
        {
            if (credentials != IntPtr.Zero)
            {
                NativeMethods.CredFree(credentials);
            }
        }
    }
}

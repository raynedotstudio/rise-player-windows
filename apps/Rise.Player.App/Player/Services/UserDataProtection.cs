using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Rise.App.Player.Services;

// Encrypts secrets (streaming sign-in tokens) with Windows DPAPI, so only the signed-in Windows user on this
// machine can read them back. Other platforms keep secrets in their own keychain; this never crosses into the core.
internal static partial class UserDataProtection
{
    // Ties the encrypted data to this app, so another program running as the same user cannot simply ask DPAPI to decrypt it.
    private static readonly byte[] Entropy = "RiseMediaPlayer.Secrets.v1"u8.ToArray();

    private const uint UiForbidden = 0x1;

    internal static byte[] Protect(ReadOnlySpan<byte> plain) => Transform(plain, protect: true);

    // Throws when the data was not protected by this user on this machine, or has been altered.
    internal static byte[] Unprotect(ReadOnlySpan<byte> protectedData) => Transform(protectedData, protect: false);

    private static unsafe byte[] Transform(ReadOnlySpan<byte> input, bool protect)
    {
        fixed (byte* inputPtr = input)
        fixed (byte* entropyPtr = Entropy)
        {
            var inBlob = new DataBlob((uint)input.Length, (nint)inputPtr);
            var entropy = new DataBlob((uint)Entropy.Length, (nint)entropyPtr);
            var ok = protect
                ? CryptProtectData(in inBlob, null, in entropy, 0, 0, UiForbidden, out var outBlob)
                : CryptUnprotectData(in inBlob, 0, in entropy, 0, 0, UiForbidden, out outBlob);
            if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                return new ReadOnlySpan<byte>((void*)outBlob.Data, checked((int)outBlob.Size)).ToArray();
            }
            finally
            {
                LocalFree(outBlob.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DataBlob(uint size, nint data)
    {
        public readonly uint Size = size;
        public readonly nint Data = data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(in DataBlob dataIn, string? description, in DataBlob entropy,
        nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(in DataBlob dataIn, nint description, in DataBlob entropy,
        nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}

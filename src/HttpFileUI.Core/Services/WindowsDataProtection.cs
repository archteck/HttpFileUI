using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace HttpFileUI.Core.Services;

/// <summary>
/// Decrypts the <c>"provider": "Encrypted"</c> values of Visual Studio's environment files: DPAPI for the current user,
/// no extra entropy. Calls crypt32 directly so no extra package is needed.
/// </summary>
internal static partial class WindowsDataProtection
{
    private const int UiForbidden = 0x1;

    [SupportedOSPlatform("windows")]
    public static byte[] Unprotect(byte[] data)
    {
        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var output = default(DataBlob);
        try
        {
            var input = new DataBlob { Size = data.Length, Data = dataHandle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output))
            {
                throw new InvalidOperationException($"CryptUnprotectData failed ({Marshal.GetLastPInvokeError()}).");
            }

            var bytes = new byte[output.Size];
            Marshal.Copy(output.Data, bytes, 0, output.Size);
            return bytes;
        }
        finally
        {
            dataHandle.Free();
            if (output.Data != IntPtr.Zero)
            {
                LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr LocalFree(IntPtr memory);
}

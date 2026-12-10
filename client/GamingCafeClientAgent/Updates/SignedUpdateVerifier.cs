using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace GamingCafe.ClientAgent.Updates;

public interface IAuthenticodeVerifier
{
    (bool IsTrusted, string Reason) VerifyFileSignature(string filePath);
}

public sealed class WindowsAuthenticodeVerifier : IAuthenticodeVerifier
{
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionId, ref WinTrustData pWinTrustData);

    public (bool IsTrusted, string Reason) VerifyFileSignature(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return (false, "Update package file is missing.");

        if (!OperatingSystem.IsWindows())
            return (false, "Authenticode verification requires Windows.");

        var fileInfo = new WinTrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            pcwszFilePath = Path.GetFullPath(filePath),
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero
        };

        IntPtr filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var actionId = ActionGenericVerifyV2;
            var trustData = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeWholeChain,
                dwUnionChoice = WtdChoiceFile,
                pFile = filePtr,
                dwStateAction = WtdStateActionVerify
            };

            int result = WinVerifyTrust(new IntPtr(-1), ref actionId, ref trustData);
            trustData.dwStateAction = WtdStateActionClose;
            _ = WinVerifyTrust(new IntPtr(-1), ref actionId, ref trustData);

            return result == 0
                ? (true, "Valid trusted Authenticode signature.")
                : (false, $"Authenticode signature verification failed (0x{result:X8}). Unsigned or untrusted update executables are rejected.");
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(filePtr);
            Marshal.FreeHGlobal(filePtr);
        }
    }
}

public sealed class SignedUpdateVerifier(IAuthenticodeVerifier? authenticodeVerifier = null)
{
    private readonly IAuthenticodeVerifier _authenticode = authenticodeVerifier ?? new WindowsAuthenticodeVerifier();

    public static bool VerifySha256(ReadOnlySpan<byte> payloadBytes, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256Hex)) return false;
        byte[] expectedBytes;
        try { expectedBytes = Convert.FromHexString(expectedSha256Hex.Trim()); }
        catch (FormatException) { return false; }

        if (expectedBytes.Length != 32) return false;
        Span<byte> actual = stackalloc byte[32];
        SHA256.HashData(payloadBytes, actual);
        return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || string.IsNullOrWhiteSpace(expectedSha256Hex))
            return false;

        byte[] expectedBytes;
        try { expectedBytes = Convert.FromHexString(expectedSha256Hex.Trim()); }
        catch (FormatException) { return false; }

        if (expectedBytes.Length != 32) return false;
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> actual = stackalloc byte[32];
        SHA256.HashData(stream, actual);
        return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
    }

    public (bool Valid, string Message) VerifyDownloadedPackage(string filePath, string expectedSha256Hex, bool requireSignature = true)
    {
        if (!VerifyFileSha256(filePath, expectedSha256Hex))
            return (false, "SHA-256 integrity verification failed; update payload does not match signed manifest.");

        if (!requireSignature)
            return (true, "SHA-256 package digest verified.");

        var (trusted, reason) = _authenticode.VerifyFileSignature(filePath);
        return trusted ? (true, reason) : (false, reason);
    }
}

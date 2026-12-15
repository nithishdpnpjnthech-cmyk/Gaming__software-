using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Collections.Generic;

namespace GamingCafe.ClientAgent.Updates;

public interface IAuthenticodeVerifier
{
    (bool IsTrusted, string Reason) VerifyFileSignature(string filePath);
}

public sealed class WindowsAuthenticodeVerifier(Func<IEnumerable<string>?>? approvedSigners = null) : IAuthenticodeVerifier
{
    private readonly Func<IEnumerable<string>?> _approvedSigners = approvedSigners ?? (() => Array.Empty<string>());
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

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr providerData, uint signerIndex,
        [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);

    // Leading members of CRYPT_PROVIDER_SGNR and CRYPT_PROVIDER_CERT, as returned by WinTrust.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderSignerPrefix
    {
        public uint cbStruct;
        public System.Runtime.InteropServices.ComTypes.FILETIME verifyAsOf;
        public uint certificateCount;
        public IntPtr certificateChain;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificatePrefix
    {
        public uint cbStruct;
        public IntPtr certificateContext;
    }

    internal static bool IsApprovedSigner(string? signerSha256, IEnumerable<string>? approved)
    {
        if (string.IsNullOrWhiteSpace(signerSha256) || approved is null) return false;
        byte[] actual;
        try { actual = Convert.FromHexString(signerSha256); }
        catch (FormatException) { return false; }
        if (actual.Length != 32) return false;
        foreach (var pin in approved)
        {
            if (string.IsNullOrWhiteSpace(pin)) continue;
            try
            {
                var candidate = Convert.FromHexString(pin.Replace(" ", "").Replace(":", ""));
                if (candidate.Length == 32 && CryptographicOperations.FixedTimeEquals(actual, candidate)) return true;
            }
            catch (FormatException) { /* an invalid entry never authorizes a signer */ }
        }
        return false;
    }

    private static string? VerifiedSignerSha256(IntPtr stateData)
    {
        var provider = WTHelperProvDataFromStateData(stateData);
        if (provider == IntPtr.Zero) return null;
        var signerPointer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
        if (signerPointer == IntPtr.Zero) return null;
        var signer = Marshal.PtrToStructure<ProviderSignerPrefix>(signerPointer);
        if (signer.certificateCount == 0 || signer.certificateChain == IntPtr.Zero) return null;
        var providerCertificate = Marshal.PtrToStructure<ProviderCertificatePrefix>(signer.certificateChain);
        if (providerCertificate.certificateContext == IntPtr.Zero) return null;
        using var certificate = new X509Certificate2(providerCertificate.certificateContext);
        return certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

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

            try
            {
                int result = WinVerifyTrust(new IntPtr(-1), ref actionId, ref trustData);
                if (result != 0)
                    return (false, $"Authenticode signature verification failed (0x{result:X8}). Unsigned or untrusted update executables are rejected.");
                var signer = VerifiedSignerSha256(trustData.hWVTStateData);
                return IsApprovedSigner(signer, _approvedSigners())
                    ? (true, "Valid Authenticode signature from an approved update publisher.")
                    : (false, "Authenticode signer is not an approved update publisher; configure its independently verified SHA-256 certificate fingerprint.");
            }
            catch (Exception ex) when (ex is CryptographicException or EntryPointNotFoundException or DllNotFoundException or InvalidOperationException)
            {
                return (false, "Authenticode publisher verification could not be completed.");
            }
            finally
            {
                trustData.dwStateAction = WtdStateActionClose;
                _ = WinVerifyTrust(new IntPtr(-1), ref actionId, ref trustData);
            }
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

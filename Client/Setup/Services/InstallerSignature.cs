using System.IO;
using System.Runtime.InteropServices;

namespace GamingCafe.AgentSetup.Services;

/// <summary>
/// Whether this installer executable carries a valid Authenticode signature that Windows already trusts on this PC.
/// Publisher trust (for an internal publisher: its public certificate) must have been established independently
/// of this installer, so a valid signature is what lets a site installer's embedded certificate pin be believed.
/// Anything else (unsigned, tampered, untrusted publisher, revoked, verification error) fails closed.
/// </summary>
internal static class InstallerSignature
{
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice;
        public uint fdwRevocationChecks; public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction;
        public IntPtr hWVTStateData; public IntPtr pwszURLReference; public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionId, ref WinTrustData pWinTrustData);

    public static bool IsOwnSignatureTrusted(out string reason)
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) { reason = "The installer path could not be determined."; return false; }
        return IsFileSignatureTrusted(path, out reason);
    }

    /// <summary>
    /// The SHA-256 of the certificate that signed this installer, but only when Windows already trusts that signature on
    /// this PC. It is what lets a PC pin "updates signed by the publisher of the installer I was installed from"; an
    /// unsigned or untrusted installer yields null, so no signer is ever pinned on the strength of an unverified file.
    /// </summary>
    public static string? TrustedOwnSignerSha256()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path) || !IsFileSignatureTrusted(path, out _)) return null;
        try
        {
#pragma warning disable SYSLIB0057 // The signer certificate is read from a file whose signature WinVerifyTrust has just accepted.
            using var certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    internal static bool IsFileSignatureTrusted(string path, out string reason)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) { reason = "The installer file could not be checked."; return false; }
        var info = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = Path.GetFullPath(path) };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(info, filePointer, false);
            var action = ActionGenericVerifyV2;
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(), dwUIChoice = 2 /* none */, fdwRevocationChecks = 1 /* whole chain */,
                dwUnionChoice = 1 /* file */, pFile = filePointer, dwStateAction = 1 /* verify */,
            };
            try
            {
                var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                reason = result == 0 ? "The installer has a valid signature from a publisher trusted on this PC."
                    : $"The installer is unsigned or its publisher is not trusted on this PC (0x{result:X8}).";
                return result == 0;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or InvalidOperationException)
            { reason = "The installer signature could not be verified."; return false; }
            finally { data.dwStateAction = 2; _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data); }
        }
        finally { Marshal.DestroyStructure<WinTrustFileInfo>(filePointer); Marshal.FreeHGlobal(filePointer); }
    }
}

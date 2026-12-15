using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace GamingCafe.Shared.Security;

public static class PublicCertificateTrust
{
    /// <summary>
    /// Hex digits of the SHA-256 fingerprint that form the pairing code (20 digits = 80 bits). The Admin PC shows the code;
    /// the gaming PC operator types it. Producing a different certificate whose fingerprint starts with the same 80 bits is
    /// computationally impractical, so the short code verifies the certificate as reliably as the full fingerprint for this
    /// purpose, while being easy to read out and type.
    /// </summary>
    public const int PairingCodeHexDigits = 20;

    /// <summary>"BD97-7E18-CC86-B2BE-6556" for the certificate's SHA-256 fingerprint.</summary>
    public static string PairingCode(X509Certificate2 cert) => PairingCode(cert.GetCertHash(HashAlgorithmName.SHA256));

    public static string PairingCode(byte[] sha256)
    {
        var hex = Convert.ToHexString(sha256)[..PairingCodeHexDigits];
        return string.Join("-", hex.Chunk(4).Select(c => new string(c)));
    }

    /// <summary>Accepts the full SHA-256 fingerprint (64 hex digits) or the pairing code (20 hex digits); separators ignored.</summary>
    public static (bool Succeeded, string Message, string? Thumbprint) Validate(
        X509Certificate2 cert, string? expectedSha256, bool administratorAuthorized)
    {
        if (cert.HasPrivateKey)
            return (false, "Certificates containing a private key are prohibited on gaming stations.", null);
        var fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
        if (!administratorAuthorized)
            return (false, "Administrator authorization is required before changing Windows certificate trust.", fingerprint);
        var normalized = (expectedSha256 ?? string.Empty).Replace(" ", "").Replace(":", "").Replace("-", "").Trim();
        byte[] expected;
        try { expected = Convert.FromHexString(normalized); }
        catch (FormatException) { return (false, "Enter the pairing code (or the full SHA-256 fingerprint) shown on the Admin PC.", fingerprint); }
        var actual = cert.GetCertHash(HashAlgorithmName.SHA256);
        var matches = expected.Length switch
        {
            32 => CryptographicOperations.FixedTimeEquals(expected, actual),
            PairingCodeHexDigits / 2 => CryptographicOperations.FixedTimeEquals(expected, actual.AsSpan(0, PairingCodeHexDigits / 2)),
            _ => false,
        };
        if (expected.Length != 32 && expected.Length != PairingCodeHexDigits / 2)
            return (false, $"Enter the {PairingCodeHexDigits}-character pairing code (for example ABCD-1234-...) or the full 64-character SHA-256 fingerprint.", fingerprint);
        if (!matches)
            return (false, "The certificate does not match the pairing code / fingerprint from the Admin PC. Do not trust it: check the server name and ask the administrator.", fingerprint);
        var now = DateTime.UtcNow;
        if (now < cert.NotBefore.ToUniversalTime() || now >= cert.NotAfter.ToUniversalTime())
            return (false, "The approved public certificate is expired or not yet valid.", fingerprint);
        return (true, "Public certificate fingerprint and validity verified.", fingerprint);
    }
}

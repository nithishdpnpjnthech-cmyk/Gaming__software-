using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace GamingCafe.Shared.Security;

public static class PublicCertificateTrust
{
    public static (bool Succeeded, string Message, string? Thumbprint) Validate(
        X509Certificate2 cert, string? expectedSha256, bool administratorAuthorized)
    {
        if (cert.HasPrivateKey)
            return (false, "Certificates containing a private key are prohibited on gaming stations.", null);
        var fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
        if (!administratorAuthorized)
            return (false, "Administrator authorization is required before changing Windows certificate trust.", fingerprint);
        var normalized = (expectedSha256 ?? string.Empty).Replace(" ", "").Replace(":", "");
        byte[] expected;
        try { expected = Convert.FromHexString(normalized); }
        catch (FormatException) { return (false, "Enter the independently verified SHA-256 certificate fingerprint.", fingerprint); }
        if (expected.Length != 32 || !CryptographicOperations.FixedTimeEquals(expected, cert.GetCertHash(HashAlgorithmName.SHA256)))
            return (false, "Certificate fingerprint does not match the independently verified SHA-256 fingerprint.", fingerprint);
        var now = DateTime.UtcNow;
        if (now < cert.NotBefore.ToUniversalTime() || now >= cert.NotAfter.ToUniversalTime())
            return (false, "The approved public certificate is expired or not yet valid.", fingerprint);
        return (true, "Public certificate fingerprint and validity verified.", fingerprint);
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Agent;

public interface IDeviceAuthenticationService
{
    string? CurrentToken { get; }
    DateTime TokenExpiresAtUtc { get; }
    bool IsTokenNearExpiry();
    void ClearToken();
    Task<bool> EnsureAuthenticatedAsync(Guid backendDeviceId, CancellationToken ct);
    Task<bool> TryRenewCredentialIfNeededAsync(Guid backendDeviceId, CancellationToken ct);
}

public sealed class DeviceAuthenticationService(
    IAgentConfigurationStore configStore,
    IDeviceIdentityManager identityManager,
    IApiClient apiClient,
    ILogger<DeviceAuthenticationService> logger) : IDeviceAuthenticationService
{
    public string? CurrentToken { get; private set; }
    public DateTime TokenExpiresAtUtc { get; private set; } = DateTime.MinValue;

    public bool IsTokenNearExpiry() =>
        string.IsNullOrEmpty(CurrentToken) ||
        DateTime.UtcNow.AddSeconds(configStore.Config.TokenRefreshMarginSeconds) >= TokenExpiresAtUtc;

    public void ClearToken()
    {
        CurrentToken = null;
        TokenExpiresAtUtc = DateTime.MinValue;
    }

    public async Task<bool> EnsureAuthenticatedAsync(Guid backendDeviceId, CancellationToken ct)
    {
        if (!IsTokenNearExpiry())
            return true;

        logger.LogInformation("Requesting device authentication challenge...");
        var challenge = await apiClient.RequestChallengeAsync(
            backendDeviceId, identityManager.Identity.DeviceCode, identityManager.Identity.CertificateThumbprint, ct);

        if (challenge == null)
        {
            logger.LogWarning("Failed to obtain challenge from backend: {Detail}",
                apiClient.LastConnectionError ?? "Challenge rejected.");
            return false;
        }

        string signature = identityManager.SignChallenge(challenge.Challenge);
        var authRequest = new DeviceAuthRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = identityManager.Identity.DeviceCode,
            CertificateThumbprint = identityManager.Identity.CertificateThumbprint,
            Challenge = challenge.Challenge,
            ChallengeSignature = signature,
            CertificateBase64 = identityManager.Identity.CertificateBase64
        };

        var authResponse = await apiClient.AuthenticateDeviceAsync(authRequest, ct);
        if (authResponse != null && !string.IsNullOrEmpty(authResponse.AccessToken))
        {
            CurrentToken = authResponse.AccessToken;
            TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(authResponse.ExpiresInSeconds);
            logger.LogInformation("Device authenticated successfully. JWT expires at {Expiry:u}.", TokenExpiresAtUtc);
            return true;
        }

        logger.LogWarning("Device authentication failed: {Detail}", apiClient.LastConnectionError ?? "Credentials rejected.");
        return false;
    }

    public async Task<bool> TryRenewCredentialIfNeededAsync(Guid backendDeviceId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(CurrentToken) || !identityManager.NeedsCertificateRenewal(30))
            return false;

        logger.LogInformation("Device certificate approaches expiry; initiating automated credential renewal...");
        var challenge = await apiClient.RequestChallengeAsync(
            backendDeviceId, identityManager.Identity.DeviceCode, identityManager.Identity.CertificateThumbprint, ct);
        if (challenge == null) return false;

        var (candidate, newSig) = identityManager.CreateRenewalCandidate(challenge.Challenge);
        var req = new DeviceCredentialRenewalRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = identityManager.Identity.DeviceCode,
            CurrentThumbprint = identityManager.Identity.CertificateThumbprint,
            NewCertificateThumbprint = candidate.CertificateThumbprint,
            NewCertificateSerialNumber = candidate.CertificateSerialNumber,
            NewCertificateSubject = candidate.CertificateSubject,
            NewCertificateBase64 = candidate.CertificateBase64,
            Challenge = challenge.Challenge,
            NewKeyChallengeSignature = newSig
        };

        var renewed = await apiClient.RenewCredentialAsync(req, CurrentToken, ct);
        if (renewed == null || string.IsNullOrEmpty(renewed.AccessToken))
        {
            logger.LogWarning("Automated credential renewal was declined by the backend.");
            return false;
        }

        await identityManager.CommitRenewedIdentityAsync(candidate);
        CurrentToken = renewed.AccessToken;
        TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(renewed.ExpiresInSeconds);
        logger.LogInformation("Device credential rotated cleanly. New thumbprint: {Thumbprint}", candidate.CertificateThumbprint);
        return true;
    }
}

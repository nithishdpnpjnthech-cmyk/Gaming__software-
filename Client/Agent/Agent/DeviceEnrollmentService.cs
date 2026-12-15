using System;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Agent;

public interface IDeviceEnrollmentService
{
    DeviceEnrollmentSnapshot CurrentEnrollment { get; }
    Task<bool> TryRegisterAsync(string agentVersion, CancellationToken ct);
    Task<bool> EnsureApprovedAsync(Guid backendDeviceId, Func<Task> onAuthorizationDenied, CancellationToken ct, string? agentVersion = null);
}

public sealed class DeviceEnrollmentService(
    IAgentConfigurationStore configStore,
    IDeviceIdentityManager identityManager,
    IApiClient apiClient,
    IHardwareMonitor hardwareMonitor,
    ILockScreenIpcServer ipcServer,
    ILogger<DeviceEnrollmentService> logger) : IDeviceEnrollmentService
{
    private DeviceEnrollmentSnapshot _enrollment = new(null, null, false);
    public DeviceEnrollmentSnapshot CurrentEnrollment => _enrollment;

    // This wait is also how a PC finds its server again after a restart or an outage, so it stays short:
    // one small request every ten seconds is nothing on a cafe LAN.
    internal static int NextPollSeconds(int current) => Math.Min(current * 2, 10);

    public async Task<bool> TryRegisterAsync(string agentVersion, CancellationToken ct)
    {
        var nics = hardwareMonitor.GetNetworkInterfaces();
        var regDto = new DeviceRegistrationRequestDto
        {
            DeviceCode = identityManager.Identity.DeviceCode,
            DisplayName = configStore.Config.DisplayName ?? identityManager.Identity.Hostname,
            Hostname = identityManager.Identity.Hostname,
            HardwareFingerprintHash = identityManager.Identity.HardwareFingerprintHash,
            AgentVersion = agentVersion,
            CertificateThumbprint = identityManager.Identity.CertificateThumbprint,
            CertificateSerialNumber = identityManager.Identity.CertificateSerialNumber,
            CertificateSubject = identityManager.Identity.CertificateSubject,
            NetworkInterfaces = nics
        };

        var response = await apiClient.RegisterDeviceAsync(regDto, ct);
        if (response != null && response.BackendDeviceId != Guid.Empty)
        {
            await identityManager.SaveBackendRegistrationAsync(response.BackendDeviceId, configStore.Config.ServerBaseUrl);
            configStore.Config.BackendDeviceId = response.BackendDeviceId;
            await configStore.SaveAsync(configStore.Config);

            logger.LogInformation("Registration completed! Backend DeviceId: {Id}, Status: {Status}",
                response.BackendDeviceId, response.RegistrationStatus);
            return true;
        }

        logger.LogWarning("Registration failed or backend unavailable: {Detail}",
            apiClient.LastConnectionError ?? "Retrying automatically.");
        return false;
    }

    public async Task<bool> EnsureApprovedAsync(Guid backendDeviceId, Func<Task> onAuthorizationDenied, CancellationToken ct, string? agentVersion = null)
    {
        int backoffSeconds = 5;
        bool revocationLockSent = false;
        int? rotatedRevision = null;
        string? submittedThumbprint = null;
        var effectiveAgentVersion = string.IsNullOrWhiteSpace(agentVersion)
            ? typeof(DeviceEnrollmentService).Assembly.GetName().Version?.ToString() ?? "1.0.0"
            : agentVersion;

        while (!ct.IsCancellationRequested)
        {
            var status = await apiClient.PollApprovalStatusAsync(
                backendDeviceId, identityManager.Identity.DeviceCode, ct);

            var snapshot = status is null
                ? _enrollment with { IsAvailable = false }
                : new DeviceEnrollmentSnapshot(status.RegistrationStatus, status.CredentialStatus, true);

            if (status != null && snapshot.IsAuthorizationDenied)
            {
                await onAuthorizationDenied();
            }

            if (snapshot != _enrollment)
            {
                _enrollment = snapshot;
                await ipcServer.BroadcastMessageAsync(DeviceEnrollmentSnapshot.MessageType, snapshot);
            }

            if (status != null)
            {
                if (snapshot.IsAuthorized)
                {
                    logger.LogInformation("Device is APPROVED and credentials are ACTIVE.");
                    return true;
                }

                bool reenrollmentAuthorized = status.ReenrollmentAuthorized ||
                    (status.RegistrationStatus == RegistrationStatuses.Pending &&
                     status.CredentialStatus == CredentialStatuses.Revoked);
                if (reenrollmentAuthorized)
                {
                    revocationLockSent = false;
                    backoffSeconds = 5;
                    if (rotatedRevision != status.EnrollmentRevision ||
                        !string.Equals(submittedThumbprint, identityManager.Identity.CertificateThumbprint, StringComparison.OrdinalIgnoreCase))
                    {
                        if (rotatedRevision != status.EnrollmentRevision)
                        {
                            await identityManager.RotateForReenrollmentAsync();
                            rotatedRevision = status.EnrollmentRevision;
                            submittedThumbprint = null;
                        }

                        if (await TryRegisterAsync(effectiveAgentVersion, ct))
                        {
                            submittedThumbprint = identityManager.Identity.CertificateThumbprint;
                            logger.LogInformation(
                                "Controlled re-enrollment authorized (revision {Revision}); replacement enrollment submitted for {DeviceCode}. Waiting for Admin Approval.",
                                status.EnrollmentRevision, identityManager.Identity.DeviceCode);
                        }
                        else
                        {
                            logger.LogWarning("Controlled re-enrollment authorized for {DeviceCode}, but submission failed; retrying shortly.",
                                identityManager.Identity.DeviceCode);
                        }
                    }

                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct);
                    continue;
                }

                if (status.RegistrationStatus == RegistrationStatuses.Rejected ||
                    status.RegistrationStatus == RegistrationStatuses.Revoked)
                {
                    rotatedRevision = null;
                    submittedThumbprint = null;
                    if (status.RegistrationStatus == RegistrationStatuses.Revoked && !revocationLockSent)
                    {
                        await ipcServer.BroadcastMessageAsync("LOCK", new { reason = "Device credential revoked" });
                        revocationLockSent = true;
                    }
                    logger.LogWarning("Device enrollment was {Status}. Checking again in 30 seconds.", status.RegistrationStatus);
                    await Task.Delay(30000, ct);
                    continue;
                }

                logger.LogInformation("Device enrollment status: {Status}. Waiting for Admin Approval...", status.RegistrationStatus);
            }
            else
            {
                logger.LogWarning("Unable to contact backend to verify approval status: {Detail}",
                    apiClient.LastConnectionError ?? "Backend unreachable.");
                await onAuthorizationDenied();
            }

            await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct);
            backoffSeconds = NextPollSeconds(backoffSeconds);
        }

        return false;
    }
}

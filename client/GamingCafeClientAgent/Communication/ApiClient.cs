using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Communication;

public interface IApiClient
{
    Task<ServerHealthResponseDto?> TestConnectionAsync(string baseUrl, CancellationToken ct = default);
    Task<DeviceRegistrationResponseDto?> RegisterDeviceAsync(DeviceRegistrationRequestDto req, CancellationToken ct = default);
    Task<DeviceApprovalStatusDto?> PollApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default);
    Task<DeviceAuthChallengeResponseDto?> RequestChallengeAsync(Guid deviceId, string deviceCode, string thumbprint, CancellationToken ct = default);
    Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, string token, CancellationToken ct = default);
    Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto req, CancellationToken ct = default);
}

public class ApiClient : IApiClient
{
    private readonly HttpClient _http;
    private readonly IAgentConfigurationStore _configStore;
    private readonly ILogger<ApiClient> _logger;

    public ApiClient(HttpClient http, IAgentConfigurationStore configStore, ILogger<ApiClient> logger)
    {
        _http = http;
        _configStore = configStore;
        _logger = logger;
    }

    private string BaseUrl => _configStore.Config.ServerBaseUrl;

    public async Task<ServerHealthResponseDto?> TestConnectionAsync(string baseUrl, CancellationToken ct = default)
    {
        try
        {
            var url = $"{baseUrl.TrimEnd('/')}/api/health";
            return await _http.GetFromJsonAsync<ServerHealthResponseDto>(url, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Health check failed ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    }

    public async Task<DeviceRegistrationResponseDto?> RegisterDeviceAsync(DeviceRegistrationRequestDto req, CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync($"{BaseUrl}/api/devices/register", req, ct);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>(cancellationToken: ct);
            }
            _logger.LogWarning("Device registration failed with HTTP {StatusCode}.", (int)response.StatusCode);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Device registration failed ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    }

    public async Task<DeviceApprovalStatusDto?> PollApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default)
    {
        try
        {
            var url = $"{BaseUrl}/api/devices/status/poll?deviceId={deviceId}&deviceCode={Uri.EscapeDataString(deviceCode)}";
            return await _http.GetFromJsonAsync<DeviceApprovalStatusDto>(url, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Approval status request failed ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    }

    public async Task<DeviceAuthChallengeResponseDto?> RequestChallengeAsync(Guid deviceId, string deviceCode, string thumbprint, CancellationToken ct = default)
    {
        try
        {
            var req = new DeviceAuthChallengeRequestDto
            {
                DeviceId = deviceId,
                DeviceCode = deviceCode,
                CertificateThumbprint = thumbprint
            };

            var response = await _http.PostAsJsonAsync($"{BaseUrl}/api/auth/device/challenge", req, ct);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<DeviceAuthChallengeResponseDto>(cancellationToken: ct);
            }
            _logger.LogWarning("Device challenge failed with HTTP {StatusCode}.", (int)response.StatusCode);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Device challenge failed ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    }

    public async Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, string token, CancellationToken ct = default)
    {
        const int maxAttempts = 3;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(250 * (1 << (attempt - 1))), ct);

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/devices/commands/ack")
            {
                Content = JsonContent.Create(ack)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                using var response = await _http.SendAsync(request, ct);
                if (response.IsSuccessStatusCode) return true;
                if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests) &&
                    (int)response.StatusCode is < 500 or >= 600)
                    return false;
            }
            catch (HttpRequestException) when (!ct.IsCancellationRequested) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }

        return false;
    }

    public async Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto req, CancellationToken ct = default)
    {
        try
        {
            var response = await _http.PostAsJsonAsync($"{BaseUrl}/api/auth/device/login", req, ct);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<DeviceAuthResponseDto>(cancellationToken: ct);
            }
            _logger.LogWarning("Device authentication failed with HTTP {StatusCode}.", (int)response.StatusCode);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Device authentication failed ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    }
}

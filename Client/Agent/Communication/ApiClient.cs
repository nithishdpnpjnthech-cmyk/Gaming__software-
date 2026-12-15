using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Communication;

public interface IApiClient
{
    string? LastConnectionError => null;
    Task<ServerHealthResponseDto?> TestConnectionAsync(string baseUrl, CancellationToken ct = default);
    Task<DeviceRegistrationResponseDto?> RegisterDeviceAsync(DeviceRegistrationRequestDto req, CancellationToken ct = default);
    Task<DeviceApprovalStatusDto?> PollApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default);
    Task<DeviceAuthChallengeResponseDto?> RequestChallengeAsync(Guid deviceId, string deviceCode, string thumbprint, CancellationToken ct = default);
    Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, string token, CancellationToken ct = default);
    Task<List<ApprovedGameLaunchDto>?> GetApprovedGamesAsync(string token, CancellationToken ct = default);
    Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto req, CancellationToken ct = default);
    Task<DeviceCredentialRenewalResponseDto?> RenewCredentialAsync(DeviceCredentialRenewalRequestDto req, string token, CancellationToken ct = default) =>
        Task.FromResult<DeviceCredentialRenewalResponseDto?>(null);
    /// <summary>The Admin's timer and warning settings for Gamer PCs (null when unavailable: the last known copy stays).</summary>
    Task<TimerSettingsDto?> GetTimerSettingsAsync(string token, CancellationToken ct = default) => Task.FromResult<TimerSettingsDto?>(null);
    /// <summary>Customer portal call on behalf of the signed-in customer: device bearer token plus the customer session header.</summary>
    Task<(int Status, string Body)> CustomerPortalAsync(HttpMethod method, string path, string? jsonBody, string deviceToken, string? customerSession, CancellationToken ct = default) =>
        Task.FromResult((503, "{\"code\":\"unavailable\",\"message\":\"The customer service is not available.\"}"));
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
    public string? LastConnectionError { get; private set; }

    public async Task<ServerHealthResponseDto?> TestConnectionAsync(string baseUrl, CancellationToken ct = default)
    {
        try
        {
            var url = $"{baseUrl.TrimEnd('/')}/api/health";
            var health = await _http.GetFromJsonAsync<ServerHealthResponseDto>(url, ct);
            LastConnectionError = null;
            return health;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LastConnectionError = ServerTlsDiagnostics.TranslateConnectionException(ex);
            _logger.LogWarning("Health check failed ({ErrorType}): {Reason}", ex.GetType().Name, LastConnectionError);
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

    public async Task<List<ApprovedGameLaunchDto>?> GetApprovedGamesAsync(string token, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/api/device/games/catalog");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<List<ApprovedGameLaunchDto>>(cancellationToken: ct);
            _logger.LogWarning("Approved game catalog request failed with HTTP {StatusCode}.", (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogWarning("Approved game catalog request failed ({ErrorType}).", ex.GetType().Name); }
        return null;
    }

    public async Task<TimerSettingsDto?> GetTimerSettingsAsync(string token, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/api/device/settings/timer");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<TimerSettingsDto>(cancellationToken: ct);
            _logger.LogWarning("Timer settings request failed with HTTP {StatusCode}.", (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogWarning("Timer settings request failed ({ErrorType}).", ex.GetType().Name); }
        return null;
    }

    public async Task<(int Status, string Body)> CustomerPortalAsync(HttpMethod method, string path, string? jsonBody, string deviceToken, string? customerSession, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(method, $"{BaseUrl}/api/customer-portal/{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
            if (!string.IsNullOrEmpty(customerSession)) request.Headers.Add("X-GCMS-Customer-Session", customerSession);
            if (jsonBody != null) request.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return ((int)response.StatusCode, string.IsNullOrWhiteSpace(body) ? "{}" : body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Customer portal request failed ({ErrorType}).", ex.GetType().Name);
            return (503, "{\"code\":\"unreachable\",\"message\":\"The server could not be reached. Please ask at the counter.\"}");
        }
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
            LastConnectionError = ServerTlsDiagnostics.TranslateConnectionException(ex);
            _logger.LogWarning("Device authentication failed ({ErrorType}): {Reason}", ex.GetType().Name, LastConnectionError);
            return null;
        }
    }

    public async Task<DeviceCredentialRenewalResponseDto?> RenewCredentialAsync(DeviceCredentialRenewalRequestDto req, string token, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/auth/device/renew")
            {
                Content = JsonContent.Create(req)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                LastConnectionError = null;
                return await response.Content.ReadFromJsonAsync<DeviceCredentialRenewalResponseDto>(cancellationToken: ct);
            }
            _logger.LogWarning("Credential renewal failed with HTTP {StatusCode}.", (int)response.StatusCode);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LastConnectionError = ServerTlsDiagnostics.TranslateConnectionException(ex);
            _logger.LogWarning("Credential renewal failed ({ErrorType}): {Reason}", ex.GetType().Name, LastConnectionError);
            return null;
        }
    }
}

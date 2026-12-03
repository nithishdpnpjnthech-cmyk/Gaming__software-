using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.DeviceSimulator;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var opts = SimulatorOptions.Parse(args);
        Console.WriteLine($"[SIMULATOR] Server={opts.ServerUrl}, Devices={opts.DeviceCount}, Prefix={opts.DevicePrefix}, Interval={opts.HeartbeatIntervalSeconds}s, Scenario={opts.Scenario}");

        using var http = new HttpClient { BaseAddress = new Uri(opts.ServerUrl.TrimEnd('/')) };
        string? adminJwt = opts.AdminToken;
        if (string.IsNullOrWhiteSpace(adminJwt) && !string.IsNullOrWhiteSpace(opts.AdminUser))
        {
            var loginResp = await http.PostAsJsonAsync("/api/auth/login", new { Username = opts.AdminUser, Password = opts.AdminPassword });
            if (!loginResp.IsSuccessStatusCode)
            {
                Console.Error.WriteLine($"[SIMULATOR] Admin login failed: HTTP {(int)loginResp.StatusCode}");
                return 1;
            }
            var loginJson = await loginResp.Content.ReadFromJsonAsync<AdminLoginResult>();
            adminJwt = loginJson?.Token;
        }

        if (!string.IsNullOrWhiteSpace(adminJwt))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminJwt);
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        if (opts.RunSeconds > 0)
            cts.CancelAfter(TimeSpan.FromSeconds(opts.RunSeconds));

        var devices = Enumerable.Range(1, opts.DeviceCount)
            .Select(i => new SimulatedDevice(i, opts.DevicePrefix, opts.ServerUrl))
            .ToList();

        try
        {
            // Register, approve, authenticate with the same certificate protocol as the agent, and connect.
            foreach (var dev in devices)
            {
                await dev.RegisterAsync(http, cts.Token);
                if (!string.IsNullOrWhiteSpace(adminJwt))
                    await dev.ApproveAsync(http, cts.Token);

                if (opts.Scenario == "invalid-auth")
                {
                    await dev.TestInvalidSignatureAsync(http, cts.Token);
                    continue;
                }

                await dev.AuthenticateAsync(http, cts.Token);
                await dev.ConnectSignalRAsync(cts.Token);
            }

            if (opts.Scenario == "invalid-auth")
            {
                Console.WriteLine("[SIMULATOR] Invalid-auth scenario completed.");
                return 0;
            }

            // Scenario-specific checks
            if (opts.Scenario == "duplicate" && devices.Count > 0)
            {
                await devices[0].SendHeartbeatOnceAsync(cts.Token, seqOverride: null);
                await devices[0].SendHeartbeatOnceAsync(cts.Token, seqOverride: devices[0].CurrentSequence); // duplicate!
            }
            else if (opts.Scenario == "disconnect-reconnect" && devices.Count > 0)
            {
                await devices[0].SendHeartbeatOnceAsync(cts.Token);
                await devices[0].DisconnectAndReconnectAsync(cts.Token);
                await devices[0].SendHeartbeatOnceAsync(cts.Token);
            }
            else if (opts.Scenario == "timeout" && devices.Count > 0)
            {
                await devices[0].SendHeartbeatOnceAsync(cts.Token);
                Console.WriteLine($"[{devices[0].DeviceCode}] Stopping heartbeats to allow server timeout detection...");
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, opts.RunSeconds > 0 ? opts.RunSeconds - 1 : 20)), cts.Token);
            }
            else
            {
                // Standard multi-device heartbeat loop
                var tasks = devices.Select(d => d.RunHeartbeatLoopAsync(opts.HeartbeatIntervalSeconds, cts.Token));
                await Task.WhenAll(tasks);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[SIMULATOR] Run duration completed / cancelled.");
        }
        finally
        {
            foreach (var dev in devices)
                await dev.DisposeAsync();
        }

        return 0;
    }

    private sealed class AdminLoginResult
    {
        public string Token { get; set; } = string.Empty;
    }
}

public sealed class SimulatedDevice : IAsyncDisposable
{
    private readonly int _index;
    private readonly string _serverUrl;
    private readonly RSA _rsa;
    private readonly string _publicKeyPem;
    private readonly string _thumbprint;
    private readonly X509Certificate2 _certificate;
    private HubConnection? _hub;
    private string? _jwt;
    private long _sequence;

    public string DeviceCode { get; }
    public Guid BackendDeviceId { get; private set; }
    public long CurrentSequence => _sequence;

    public SimulatedDevice(int index, string prefix, string serverUrl)
    {
        _index = index;
        _serverUrl = serverUrl.TrimEnd('/');
        DeviceCode = $"{prefix}-{index:00}";
        _rsa = RSA.Create(2048);
        _publicKeyPem = _rsa.ExportSubjectPublicKeyInfoPem();
        var request = new CertificateRequest($"CN={DeviceCode}", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        _certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        _thumbprint = Convert.ToHexString(_certificate.GetCertHash(HashAlgorithmName.SHA256));
    }

    public async Task RegisterAsync(HttpClient http, CancellationToken ct)
    {
        var req = new DeviceRegistrationRequestDto
        {
            DeviceCode = DeviceCode,
            DisplayName = $"Simulated PC {DeviceCode}",
            Hostname = $"HOST-{DeviceCode}",
            HardwareFingerprintHash = _thumbprint,
            AgentVersion = "1.0.0-sim",
            CertificateThumbprint = _thumbprint,
            CertificateSerialNumber = _certificate.SerialNumber,
            CertificateSubject = _certificate.Subject,
            PublicKeyPem = _publicKeyPem,
            NetworkInterfaces = new List<NetworkInterfaceDto>
            {
                new() { InterfaceName = "Ethernet", MacAddress = $"AA:BB:CC:DD:EE:{_index:X2}", IpAddress = $"10.0.0.{10 + _index}", SubnetCidr = "10.0.0.0/24", IsPrimary = true }
            }
        };

        var resp = await http.PostAsJsonAsync("/api/devices/register", req, ct);
        resp.EnsureSuccessStatusCode();
        var dto = (await resp.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>(ct))!;
        BackendDeviceId = dto.BackendDeviceId;
        Console.WriteLine($"[{DeviceCode}] Registered: BackendDeviceId={BackendDeviceId}, Status={dto.RegistrationStatus}");
    }

    public async Task ApproveAsync(HttpClient http, CancellationToken ct)
    {
        var resp = await http.PostAsync($"/api/devices/approvals/{BackendDeviceId}/approve", null, ct);
        resp.EnsureSuccessStatusCode();
        Console.WriteLine($"[{DeviceCode}] Approved.");
    }

    public async Task TestInvalidSignatureAsync(HttpClient http, CancellationToken ct)
    {
        var chalResp = await http.PostAsJsonAsync("/api/auth/device/challenge", new DeviceAuthChallengeRequestDto
        {
            DeviceId = BackendDeviceId,
            DeviceCode = DeviceCode,
            CertificateThumbprint = _thumbprint
        }, ct);
        chalResp.EnsureSuccessStatusCode();
        var chal = (await chalResp.Content.ReadFromJsonAsync<DeviceAuthChallengeResponseDto>(ct))!;

        var loginResp = await http.PostAsJsonAsync("/api/auth/device/login", new DeviceAuthRequestDto
        {
            DeviceId = BackendDeviceId,
            DeviceCode = DeviceCode,
            CertificateThumbprint = _thumbprint,
            Challenge = chal.Challenge,
            ChallengeSignature = Convert.ToHexString(new byte[64]),
            CertificateBase64 = Convert.ToBase64String(_certificate.RawData)
        }, ct);
        Console.WriteLine($"[{DeviceCode}] Invalid signature test -> HTTP {(int)loginResp.StatusCode} (expected 401)");
    }

    public async Task AuthenticateAsync(HttpClient http, CancellationToken ct)
    {
        var chalResp = await http.PostAsJsonAsync("/api/auth/device/challenge", new DeviceAuthChallengeRequestDto
        {
            DeviceId = BackendDeviceId,
            DeviceCode = DeviceCode,
            CertificateThumbprint = _thumbprint
        }, ct);
        chalResp.EnsureSuccessStatusCode();
        var chal = (await chalResp.Content.ReadFromJsonAsync<DeviceAuthChallengeResponseDto>(ct))!;

        byte[] sig = _rsa.SignData(Encoding.UTF8.GetBytes(chal.Challenge), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var loginResp = await http.PostAsJsonAsync("/api/auth/device/login", new DeviceAuthRequestDto
        {
            DeviceId = BackendDeviceId,
            DeviceCode = DeviceCode,
            CertificateThumbprint = _thumbprint,
            Challenge = chal.Challenge,
            ChallengeSignature = Convert.ToHexString(sig),
            CertificateBase64 = Convert.ToBase64String(_certificate.RawData)
        }, ct);
        loginResp.EnsureSuccessStatusCode();
        var auth = (await loginResp.Content.ReadFromJsonAsync<DeviceAuthResponseDto>(ct))!;
        _jwt = auth.AccessToken;
        Console.WriteLine($"[{DeviceCode}] Authenticated (RSA PKCS#1 SHA-256 -> JWT issued).");
    }

    public async Task ConnectSignalRAsync(CancellationToken ct)
    {
        _hub = new HubConnectionBuilder()
            // This utility is evidence for an actual WSS upgrade, not merely a successful
            // SignalR negotiate response followed by a long-polling fallback.
            .WithUrl($"{_serverUrl}/hubs/agent", o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.AccessTokenProvider = () => Task.FromResult(_jwt);
            })
            .WithAutomaticReconnect()
            .Build();

        _hub.Reconnected += id => { Console.WriteLine($"[{DeviceCode}] SignalR reconnected ({id})."); return Task.CompletedTask; };
        _hub.Closed += ex => { Console.WriteLine($"[{DeviceCode}] SignalR closed: {ex?.Message ?? "graceful"}"); return Task.CompletedTask; };

        await _hub.StartAsync(ct);
        Console.WriteLine($"[{DeviceCode}] SignalR connected (ConnectionId={_hub.ConnectionId}).");
    }

    public async Task DisconnectAndReconnectAsync(CancellationToken ct)
    {
        if (_hub == null) return;
        Console.WriteLine($"[{DeviceCode}] Simulating disconnect...");
        await _hub.StopAsync(ct);
        await Task.Delay(1000, ct);
        await _hub.StartAsync(ct);
        Console.WriteLine($"[{DeviceCode}] Reconnected (State={_hub.State}).");
    }

    public async Task SendHeartbeatOnceAsync(CancellationToken ct, long? seqOverride = null)
    {
        if (_hub == null || _hub.State != HubConnectionState.Connected) return;
        long seq = seqOverride ?? Interlocked.Increment(ref _sequence);
        var hb = new HeartbeatDto
        {
            DeviceId = BackendDeviceId,
            ConnectionId = _hub.ConnectionId ?? string.Empty,
            SequenceNumber = seq,
            AgentVersion = "1.0.0-sim",
            PowerState = "ON",
            CpuUsagePercent = 15.0 + _index,
            RamUsagePercent = 45.0,
            DiskUsagePercent = 50.0
        };
        var ack = await _hub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", hb, ct);
        Console.WriteLine($"[{DeviceCode}] Heartbeat seq={seq} -> ACK Accepted={ack.Accepted}, Status={ack.Status}, ServerTs={ack.ServerTimestampUtc:O}");
    }

    public async Task RunHeartbeatLoopAsync(int intervalSeconds, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await SendHeartbeatOnceAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Console.WriteLine($"[{DeviceCode}] Heartbeat error: {ex.Message}");
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, intervalSeconds)), ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub != null) await _hub.DisposeAsync();
        _certificate.Dispose();
        _rsa.Dispose();
    }
}

public sealed record SimulatorOptions(
    string ServerUrl,
    int DeviceCount,
    string DevicePrefix,
    int HeartbeatIntervalSeconds,
    string Scenario,
    int RunSeconds,
    string? AdminUser,
    string? AdminPassword,
    string? AdminToken)
{
    public static SimulatorOptions Parse(string[] args)
    {
        string server = "http://127.0.0.1:5022";
        int devices = 3;
        string prefix = "SIM-PC";
        int interval = 5;
        string scenario = "standard";
        int runSeconds = 0;
        string? adminUser = null;
        string? adminPass = null;
        string? adminToken = null;

        for (int i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--server": server = args[++i]; break;
                case "--devices": int.TryParse(args[++i], out devices); break;
                case "--prefix": prefix = args[++i]; break;
                case "--interval": int.TryParse(args[++i], out interval); break;
                case "--scenario": scenario = args[++i]; break;
                case "--run-seconds": int.TryParse(args[++i], out runSeconds); break;
                case "--admin-user": adminUser = args[++i]; break;
                case "--admin-pass": adminPass = args[++i]; break;
                case "--admin-token": adminToken = args[++i]; break;
            }
        }
        if (!Uri.TryCreate(server, UriKind.Absolute, out var serverUri) || serverUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("--server must be an https:// URL with a certificate trusted by this machine.");
        return new SimulatorOptions(server, Math.Max(1, devices), prefix, Math.Max(1, interval), scenario, runSeconds, adminUser, adminPass, adminToken);
    }
}

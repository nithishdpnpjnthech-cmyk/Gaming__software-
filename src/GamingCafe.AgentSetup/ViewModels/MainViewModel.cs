using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.AgentSetup.ViewModels;

public class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute == null || _canExecute();
    public void Execute(object? parameter) => _execute();
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}

public class MainViewModel : INotifyPropertyChanged
{
    private static readonly string StorageDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
    private static readonly string ConfigPath = Path.Combine(StorageDir, "agent_config.json");
    private static readonly string IdentityPath = Path.Combine(StorageDir, "identity.bin");

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // Wizard Step: 1 = Welcome, 2 = Server, 3 = Device Info, 4 = Register, 5 = Approval, 6 = Complete
    private int _currentStep = 1;
    public int CurrentStep
    {
        get => _currentStep;
        set { _currentStep = value; OnPropertyChanged(); UpdateNavState(); }
    }

    // Step 2: Server Config
    private string _serverIp = "127.0.0.1";
    public string ServerIp
    {
        get => _serverIp;
        set { _serverIp = value; OnPropertyChanged(); }
    }

    private int _serverPort = 5022;
    public int ServerPort
    {
        get => _serverPort;
        set { _serverPort = value; OnPropertyChanged(); }
    }

    private bool _useHttps = false;
    public bool UseHttps
    {
        get => _useHttps;
        set { _useHttps = value; OnPropertyChanged(); }
    }

    private string _connectionStatus = "Not tested";
    public string ConnectionStatus
    {
        get => _connectionStatus;
        set { _connectionStatus = value; OnPropertyChanged(); }
    }

    private bool _isConnectionValid = false;
    public bool IsConnectionValid
    {
        get => _isConnectionValid;
        set { _isConnectionValid = value; OnPropertyChanged(); }
    }

    // Step 3: Device Info
    public string MachineName { get; } = Environment.MachineName;
    public string OperatingSystem { get; } = $"{Environment.OSVersion} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})";
    private string _deviceCode = "Generating...";
    public string DeviceCode
    {
        get => _deviceCode;
        set { _deviceCode = value; OnPropertyChanged(); }
    }

    private string _primaryMac = "Detecting...";
    public string PrimaryMac
    {
        get => _primaryMac;
        set { _primaryMac = value; OnPropertyChanged(); }
    }

    private string _thumbprint = "";
    public string Thumbprint
    {
        get => _thumbprint;
        set { _thumbprint = value; OnPropertyChanged(); }
    }

    // Step 4 & 5: Registration & Approval
    private Guid _backendDeviceId = Guid.Empty;
    public Guid BackendDeviceId
    {
        get => _backendDeviceId;
        set { _backendDeviceId = value; OnPropertyChanged(); }
    }

    private string _registrationStatus = "UNREGISTERED";
    public string RegistrationStatus
    {
        get => _registrationStatus;
        set { _registrationStatus = value; OnPropertyChanged(); }
    }

    private string _statusMessage = "";
    public string StatusMessage
    {
        get => _statusMessage;
        set { _statusMessage = value; OnPropertyChanged(); }
    }

    private bool _isBusy = false;
    public bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; OnPropertyChanged(); }
    }

    // Commands
    public ICommand NextCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand TestConnectionCommand { get; }
    public ICommand RegisterDeviceCommand { get; }
    public ICommand CheckApprovalCommand { get; }
    public ICommand FinishCommand { get; }

    public MainViewModel()
    {
        NextCommand = new RelayCommand(NextStep);
        BackCommand = new RelayCommand(PrevStep);
        TestConnectionCommand = new RelayCommand(async () => await TestConnectionAsync());
        RegisterDeviceCommand = new RelayCommand(async () => await RegisterDeviceAsync());
        CheckApprovalCommand = new RelayCommand(async () => await CheckApprovalStatusAsync());
        FinishCommand = new RelayCommand(FinishSetup);

        LoadInitialData();
    }

    private void UpdateNavState()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(IsStep4));
        OnPropertyChanged(nameof(IsStep5));
        OnPropertyChanged(nameof(IsStep6));
    }

    public bool CanGoBack => CurrentStep > 1 && CurrentStep < 6 && !IsBusy;
    public bool CanGoNext => CurrentStep < 6 && !IsBusy;

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool IsStep5 => CurrentStep == 5;
    public bool IsStep6 => CurrentStep == 6;

    private string BaseUrl => $"{(UseHttps ? "https" : "http")}://{ServerIp.Trim()}:{ServerPort}";

    private void LoadInitialData()
    {
        try
        {
            Directory.CreateDirectory(StorageDir);

            // 1. Detect MAC Address
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up &&
                                     n.NetworkInterfaceType != NetworkInterfaceType.Loopback);
            if (nic != null)
            {
                string mac = nic.GetPhysicalAddress().ToString();
                if (mac.Length == 12)
                    PrimaryMac = string.Join(":", Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)));
                else
                    PrimaryMac = mac;
            }

            // 2. Load or generate identity
            if (File.Exists(IdentityPath))
            {
                byte[] enc = File.ReadAllBytes(IdentityPath);
                byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.LocalMachine);
                using var doc = JsonDocument.Parse(raw);
                DeviceCode = doc.RootElement.GetProperty("DeviceCode").GetString() ?? "";
                Thumbprint = doc.RootElement.GetProperty("CertificateThumbprint").GetString() ?? "";
            }
            else
            {
                using var sha256 = SHA256.Create();
                string rawHardware = $"{MachineName}_{Environment.OSVersion}_{Environment.ProcessorCount}";
                string hwHash = Convert.ToHexString(sha256.ComputeHash(Encoding.UTF8.GetBytes(rawHardware)));
                DeviceCode = $"PC-{hwHash[..8]}";

                using var rsa = RSA.Create(2048);
                var req = new CertificateRequest(
                    new X500DistinguishedName($"CN=GamingCafe-Device-{DeviceCode}"),
                    rsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);

                var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
                Thumbprint = cert.Thumbprint.ToUpper();

                var identityObj = new
                {
                    LocalDeviceId = Guid.NewGuid(),
                    DeviceCode,
                    Hostname = MachineName,
                    HardwareFingerprintHash = hwHash,
                    CertificateThumbprint = Thumbprint,
                    CertificateSerialNumber = cert.SerialNumber,
                    CertificateSubject = cert.Subject,
                    CertificateBase64 = Convert.ToBase64String(cert.Export(X509ContentType.Cert))
                };

                byte[] rawBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(identityObj));
                byte[] enc = ProtectedData.Protect(rawBytes, null, DataProtectionScope.LocalMachine);
                File.WriteAllBytes(IdentityPath, enc);
            }

            // 3. Load config if exists
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("ServerHost", out var h)) ServerIp = h.GetString() ?? ServerIp;
                if (doc.RootElement.TryGetProperty("ServerPort", out var p)) ServerPort = p.GetInt32();
                if (doc.RootElement.TryGetProperty("UseHttps", out var s)) UseHttps = s.GetBoolean();
                if (doc.RootElement.TryGetProperty("BackendDeviceId", out var b) && b.TryGetGuid(out var bg))
                    BackendDeviceId = bg;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Init warning: {ex.Message}";
        }
    }

    public async Task TestConnectionAsync()
    {
        IsBusy = true;
        ConnectionStatus = "Connecting...";
        StatusMessage = "Testing TCP & HTTP connection to Gaming Cafe Server...";

        try
        {
            var res = await _http.GetFromJsonAsync<ServerHealthResponseDto>($"{BaseUrl}/api/health");
            if (res != null && res.Status == "Healthy")
            {
                ConnectionStatus = $"Connected (Server v{res.Version}, DB: {(res.DatabaseConnected ? "OK" : "Waiting")})";
                IsConnectionValid = true;
                StatusMessage = "Server connection verified successfully!";
            }
            else
            {
                ConnectionStatus = "Server reachable but reported degraded status.";
                IsConnectionValid = true;
            }
        }
        catch (Exception ex)
        {
            ConnectionStatus = $"Connection Failed: {ex.Message}";
            IsConnectionValid = false;
            StatusMessage = "Could not connect. Verify server IP, port, and LAN firewall.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RegisterDeviceAsync()
    {
        IsBusy = true;
        StatusMessage = "Submitting secure device registration to backend...";

        try
        {
            var regDto = new DeviceRegistrationRequestDto
            {
                DeviceCode = DeviceCode,
                DisplayName = MachineName,
                Hostname = MachineName,
                AgentVersion = "1.0.0",
                CertificateThumbprint = Thumbprint,
                CertificateSubject = $"CN=GamingCafe-Device-{DeviceCode}",
                NetworkInterfaces = new()
                {
                    new NetworkInterfaceDto
                    {
                        InterfaceName = "Primary",
                        MacAddress = PrimaryMac,
                        IpAddress = "127.0.0.1",
                        IsPrimary = true,
                        WolEnabled = true
                    }
                }
            };

            var res = await _http.PostAsJsonAsync($"{BaseUrl}/api/devices/register", regDto);
            if (res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>();
                if (body != null)
                {
                    BackendDeviceId = body.BackendDeviceId;
                    RegistrationStatus = body.RegistrationStatus;
                    StatusMessage = body.Message;

                    // Save config with backend device ID
                    SaveConfig();

                    CurrentStep = 5; // Move to Approval screen
                    await CheckApprovalStatusAsync();
                }
            }
            else
            {
                StatusMessage = $"Registration rejected: {res.StatusCode}";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Registration error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task CheckApprovalStatusAsync()
    {
        if (BackendDeviceId == Guid.Empty) return;

        IsBusy = true;
        StatusMessage = "Checking approval status with Admin Server...";

        try
        {
            var url = $"{BaseUrl}/api/devices/status/poll?deviceId={BackendDeviceId}&deviceCode={Uri.EscapeDataString(DeviceCode)}";
            var status = await _http.GetFromJsonAsync<DeviceApprovalStatusDto>(url);

            if (status != null)
            {
                RegistrationStatus = status.RegistrationStatus;
                StatusMessage = status.Message ?? $"Status: {status.RegistrationStatus}";

                if (status.RegistrationStatus == "APPROVED")
                {
                    await Services.InstallerService.InstallAndStartServiceAsync();
                    CurrentStep = 6; // Move to completion!
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Poll error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(StorageDir);
            var config = new
            {
                ServerHost = ServerIp.Trim(),
                ServerPort,
                UseHttps,
                HeartbeatIntervalSeconds = 5,
                TokenRefreshMarginSeconds = 180,
                BackendDeviceId = BackendDeviceId == Guid.Empty ? (Guid?)null : BackendDeviceId
            };

            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Config save error: {ex.Message}";
        }
    }

    private void NextStep()
    {
        if (CurrentStep == 2)
        {
            SaveConfig();
        }

        if (CurrentStep < 6)
            CurrentStep++;
    }

    private void PrevStep()
    {
        if (CurrentStep > 1)
            CurrentStep--;
    }

    private void FinishSetup()
    {
        SaveConfig();
        System.Windows.Application.Current.Shutdown();
    }
}

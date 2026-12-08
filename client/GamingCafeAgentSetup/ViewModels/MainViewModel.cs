using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using GamingCafe.Shared.Constants;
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

    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(5) };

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
        set { _serverIp = value; OnPropertyChanged(); OnPropertyChanged(nameof(BaseUrl)); }
    }

    private string _serverPort = "5022";
    public string ServerPort
    {
        get => _serverPort;
        set { _serverPort = value; OnPropertyChanged(); OnPropertyChanged(nameof(BaseUrl)); }
    }

    private bool _useHttps = true;
    public bool UseHttps
    {
        get => _useHttps;
        set { _useHttps = value; OnPropertyChanged(); OnPropertyChanged(nameof(BaseUrl)); }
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
    private string _displayName = Environment.MachineName;
    public string DisplayName
    {
        get => _displayName;
        set { _displayName = value; OnPropertyChanged(); }
    }

    private string? _publicKeyPem;
    private string? _hardwareFingerprint;
    private string? _certificateSerial;
    private string? _certificateSubject;
    private NetworkInterfaceDto? _primaryInterface;
    private bool _identityReady;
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
        set
        {
            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanEdit));
            UpdateNavState();
        }
    }
    public bool CanEdit => !IsBusy;

    // Commands
    public ICommand NextCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand TestConnectionCommand { get; }
    public ICommand RegisterDeviceCommand { get; }
    public ICommand CheckApprovalCommand { get; }
    public ICommand FinishCommand { get; }

    public MainViewModel()
    {
        NextCommand = new RelayCommand(NextStep, () => CanGoNext);
        BackCommand = new RelayCommand(PrevStep, () => CanGoBack);
        TestConnectionCommand = new RelayCommand(async () => await TestConnectionAsync(), () => !IsBusy);
        RegisterDeviceCommand = new RelayCommand(async () => await RegisterDeviceAsync(), () => IsStep4 && !IsBusy);
        CheckApprovalCommand = new RelayCommand(async () => await CheckApprovalStatusAsync(), () => IsStep5 && !IsBusy);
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
        CommandManager.InvalidateRequerySuggested();
    }

    public bool CanGoBack => CurrentStep > 1 && CurrentStep < 6 && !IsBusy;
    public bool CanGoNext => CurrentStep < 4 && !IsBusy;

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool IsStep5 => CurrentStep == 5;
    public bool IsStep6 => CurrentStep == 6;

    public string BaseUrl
    {
        get
        {
            var host = ServerIp.Trim();
            if (!UseHttps || Uri.CheckHostName(host) == UriHostNameType.Unknown ||
                !int.TryParse(ServerPort, out var port) || port is < 1 or > 65535)
                return string.Empty;

            return new UriBuilder(Uri.UriSchemeHttps, host, port).Uri.GetLeftPart(UriPartial.Authority);
        }
    }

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
                if (mac.Length == 12)
                {
                    _primaryInterface = new NetworkInterfaceDto
                    {
                        InterfaceName = nic.Name,
                        MacAddress = PrimaryMac,
                        IsPrimary = true
                    };
                }
            }

            var manager = new GamingCafe.ClientAgent.Security.DeviceIdentityManager();
            bool allowNewIdentity = true;
            if (File.Exists(ConfigPath))
            {
                using var config = JsonDocument.Parse(File.ReadAllText(ConfigPath));
                if (config.RootElement.TryGetProperty("BackendDeviceId", out var deviceId))
                    allowNewIdentity = deviceId.ValueKind == JsonValueKind.Null;
            }
            Task.Run(() => manager.InitializeAsync(allowNewIdentity)).GetAwaiter().GetResult();
            var identity = manager.Identity;
            DeviceCode = identity.DeviceCode;
            Thumbprint = identity.CertificateThumbprint;
            _hardwareFingerprint = identity.HardwareFingerprintHash;
            using var certificate = X509CertificateLoader.LoadCertificate(
                Convert.FromBase64String(identity.CertificateBase64));
            LoadCertificateDetails(certificate);

            _identityReady = true;

            // 3. Load config if exists
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("ServerHost", out var h)) ServerIp = h.GetString() ?? ServerIp;
                if (doc.RootElement.TryGetProperty("ServerPort", out var p) && p.TryGetInt32(out var port))
                    ServerPort = port.ToString();
                if (doc.RootElement.TryGetProperty("UseHttps", out var s)) UseHttps = s.GetBoolean();
                if (doc.RootElement.TryGetProperty("DisplayName", out var name)) DisplayName = name.GetString() ?? MachineName;
                if (doc.RootElement.TryGetProperty("BackendDeviceId", out var b) && b.TryGetGuid(out var bg))
                    BackendDeviceId = bg;
            }
        }
        catch (InvalidDataException)
        {
            StatusMessage = "This Agent identity requires supervised administrator re-enrollment. Preserve the existing files.";
        }
        catch
        {
            StatusMessage = "Setup could not read or create the local device identity or configuration.";
        }
    }

    private void LoadCertificateDetails(X509Certificate2 certificate)
    {
        using var publicKey = certificate.GetRSAPublicKey();
        if (publicKey is { KeySize: 2048 } &&
            string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            _publicKeyPem = publicKey.ExportSubjectPublicKeyInfoPem();
        }

        _certificateSerial = certificate.SerialNumber;
        _certificateSubject = certificate.Subject;
    }

    public async Task TestConnectionAsync()
    {
        if (IsBusy) return;
        var baseUrl = BaseUrl;
        if (baseUrl.Length == 0)
        {
            ConnectionStatus = "Invalid server address";
            IsConnectionValid = false;
            StatusMessage = "Enter a valid server hostname or IP address and a port from 1 to 65535.";
            return;
        }

        IsBusy = true;
        IsConnectionValid = false;
        ConnectionStatus = "Connecting...";
        StatusMessage = "Checking the server's HTTPS connection...";

        try
        {
            var endpoint = new Uri(baseUrl);
            using var dnsTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var addresses = await Dns.GetHostAddressesAsync(endpoint.IdnHost, dnsTimeout.Token);
            if (addresses.Length == 0) throw new InvalidOperationException("DNS returned no server addresses.");

            StatusMessage = "Checking the server TCP port...";
            using var tcp = new TcpClient();
            using var tcpTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(addresses, endpoint.Port, tcpTimeout.Token);

            StatusMessage = "Checking HTTPS certificate trust and API health...";
            using var health = await _http.GetAsync($"{baseUrl}/api/health");
            var res = health.IsSuccessStatusCode
                ? await health.Content.ReadFromJsonAsync<ServerHealthResponseDto>() : null;
            if (res is null || !res.DatabaseConnected || res.Status != "Healthy")
                throw new InvalidOperationException("The HTTPS server responded, but API health or PostgreSQL is unavailable.");

            StatusMessage = "Checking the SignalR route...";
            using var hub = await _http.PostAsync($"{baseUrl}/hubs/agent/negotiate?negotiateVersion=1", null);
            if (hub.StatusCode != HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("The SignalR route did not return the expected authentication challenge.");

            ConnectionStatus = $"Connected (Server v{res.Version}, DB: OK)";
            IsConnectionValid = true;
            StatusMessage = "HTTPS health and the protected SignalR route verified. The Agent connects after approval.";
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            StatusMessage = "TLS validation failed. Check the server SAN, expiration, and administrator-approved certificate trust.";
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain)
        {
            StatusMessage = "The server hostname could not be resolved. Check LAN DNS and use the hostname on the certificate.";
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex) when (ex is SocketException or HttpRequestException or OperationCanceledException or JsonException)
        {
            StatusMessage = "Connection test failed. Check the displayed server address, port, and authorized LAN firewall rule.";
        }
        finally
        {
            if (!IsConnectionValid) ConnectionStatus = "Connection failed";
            IsBusy = false;
        }
    }

    public async Task RegisterDeviceAsync()
    {
        if (IsBusy || !IsStep4) return;
        var baseUrl = BaseUrl;
        if (baseUrl.Length == 0)
        {
            StatusMessage = "Go back and enter a valid server hostname or IP address and port.";
            return;
        }

        var displayName = DisplayName.Trim();
        if (displayName.Length is 0 or > 100)
        {
            StatusMessage = "Enter a PC display name between 1 and 100 characters.";
            return;
        }

        if (!_identityReady || string.IsNullOrWhiteSpace(DeviceCode) || DeviceCode.Length > 50 ||
            string.IsNullOrWhiteSpace(Thumbprint) || _publicKeyPem is null)
        {
            StatusMessage = "The local device identity is incomplete or invalid. Contact your administrator.";
            return;
        }

        IsBusy = true;
        StatusMessage = "Submitting secure device registration to backend...";

        try
        {
            var regDto = new DeviceRegistrationRequestDto
            {
                DeviceCode = DeviceCode,
                DisplayName = displayName,
                Hostname = MachineName,
                HardwareFingerprintHash = _hardwareFingerprint,
                AgentVersion = "1.0.0",
                CertificateThumbprint = Thumbprint,
                CertificateSerialNumber = _certificateSerial,
                CertificateSubject = _certificateSubject,
                PublicKeyPem = _publicKeyPem,
                NetworkInterfaces = _primaryInterface is { } primary ? [primary] : []
            };

            using var res = await _http.PostAsJsonAsync($"{baseUrl}/api/devices/register", regDto);
            if (!res.IsSuccessStatusCode)
            {
                StatusMessage = res.StatusCode switch
                {
                    HttpStatusCode.BadRequest => "The server rejected the device details. Check the display name and device identity.",
                    HttpStatusCode.TooManyRequests => "Too many registration attempts. Wait a minute and try again.",
                    _ => "The server could not process the registration. Check the server address and try again."
                };
                return;
            }

            var body = await res.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>();
            if (body is null || body.BackendDeviceId == Guid.Empty ||
                !string.Equals(body.DeviceCode, DeviceCode, StringComparison.OrdinalIgnoreCase) ||
                body.RegistrationStatus is not ("PENDING" or "APPROVED"))
            {
                StatusMessage = "The server returned an unexpected registration result. Try again or contact your administrator.";
                return;
            }

            BackendDeviceId = body.BackendDeviceId;
            RegistrationStatus = body.RegistrationStatus;
            DisplayName = displayName;
            if (!SaveConfig()) return;

            CurrentStep = 5;
            StatusMessage = body.RegistrationStatus switch
            {
                "APPROVED" => "This device is already approved. Refresh its status to continue setup.",
                _ when body.Message == "Registration updated. Pending admin approval." =>
                    "Existing registration updated. Ask an administrator to review this device.",
                _ => "Registration submitted. Ask an administrator to review this device."
            };
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "The registration request timed out. Try again.";
        }
        catch (HttpRequestException)
        {
            StatusMessage = "Could not reach the registration server. Check your connection and try again.";
        }
        catch (JsonException)
        {
            StatusMessage = "The server returned an unreadable registration response.";
        }
        catch (NotSupportedException)
        {
            StatusMessage = "The server returned an unsupported registration response.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task CheckApprovalStatusAsync()
    {
        if (IsBusy || !IsStep5 || BackendDeviceId == Guid.Empty) return;

        IsBusy = true;
        StatusMessage = "Checking approval status with Admin Server...";

        try
        {
            var url = $"{BaseUrl}/api/devices/status/poll?deviceId={BackendDeviceId}&deviceCode={Uri.EscapeDataString(DeviceCode)}";
            var status = await _http.GetFromJsonAsync<DeviceApprovalStatusDto>(url);

            if (status is null || status.BackendDeviceId != BackendDeviceId ||
                !string.Equals(status.DeviceCode, DeviceCode, StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = "The server returned an unexpected approval status. Refresh to try again.";
                return;
            }

            RegistrationStatus = status.RegistrationStatus;
            StatusMessage = status.RegistrationStatus switch
            {
                "PENDING" => "This device is waiting for administrator approval.",
                "REJECTED" => "An administrator rejected this device. Contact your administrator before resubmitting.",
                "REVOKED" => "This device's approval was revoked. Contact your administrator.",
                RegistrationStatuses.Approved when status.CredentialStatus == CredentialStatuses.Active =>
                    "Device approved. Staging the Client Suite...",
                RegistrationStatuses.Approved =>
                    "Device approved, but its credential is inactive. Contact your administrator.",
                "NOT_FOUND" => "The server could not find this registration. Check your settings and register again.",
                _ => "The server returned an unknown approval status. Refresh to try again."
            };

            if (status.RegistrationStatus == RegistrationStatuses.Approved &&
                status.CredentialStatus == CredentialStatuses.Active)
            {
                if (await Services.InstallerService.InstallAndStartServiceAsync(ServerIp.Trim(), int.Parse(ServerPort)))
                    CurrentStep = 6;
                else
                    StatusMessage = "Device approved, but staged installation failed. Run the installer from the full Client Suite as a Windows administrator.";
            }
        }
        catch
        {
            StatusMessage = "Could not check approval status. Check the connection and try again.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(StorageDir);
            var config = File.Exists(ConfigPath)
                ? JsonNode.Parse(File.ReadAllText(ConfigPath))?.AsObject() ?? throw new JsonException()
                : new JsonObject();
            config["ServerHost"] = ServerIp.Trim();
            config["ServerPort"] = int.Parse(ServerPort);
            config["UseHttps"] = UseHttps;
            config["DisplayName"] = DisplayName;
            if (BackendDeviceId != Guid.Empty) config["BackendDeviceId"] = BackendDeviceId.ToString();

            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch
        {
            StatusMessage = "Registration was received, but setup could not save the local configuration. Check write permissions and retry.";
            return false;
        }
    }

    private void NextStep()
    {
        if (CanGoNext)
            CurrentStep++;
    }

    private void PrevStep()
    {
        if (CanGoBack)
            CurrentStep--;
    }

    private void FinishSetup()
    {
        System.Windows.Application.Current.Shutdown();
    }
}

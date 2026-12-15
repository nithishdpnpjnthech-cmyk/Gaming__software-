using System;
using System.Collections.Generic;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using GamingCafe.AgentSetup.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Win32;

namespace GamingCafe.AgentSetup.ViewModels;

public class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    private readonly Action _execute = execute;
    private readonly Func<bool>? _canExecute = canExecute;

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

    /// <summary>The Client release this wizard installs (Client\Directory.Build.props); same version as the embedded Agent.</summary>
    public static string SetupVersion => InstallerService.ProductVersion;
    private static readonly string ConfigPath = Path.Combine(StorageDir, "agent_config.json");

    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(6) };

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // Four-stage Setup Flow:
    // 1 = Welcome & Prerequisites
    // 2 = Connect, Verify Server TLS, Trust Cert & Register Station
    // 3 = Install Progress & Service Health Check
    // 4 = Finish with truthful local/backend status
    private int _currentStep = 1;
    public int CurrentStep
    {
        get => _currentStep;
        set { _currentStep = value; if (value == 4) RefreshKioskPolicyState(); OnPropertyChanged(); UpdateNavState(); }
    }

    private string _serverIp = "127.0.0.1";
    public string ServerIp
    {
        get => _serverIp;
        set { if (_serverIp != value) IsConnectionValid = false; _serverIp = value; OnPropertyChanged(); OnPropertyChanged(nameof(BaseUrl)); }
    }

    private string _serverPort = "5022";
    public string ServerPort
    {
        get => _serverPort;
        set { if (_serverPort != value) IsConnectionValid = false; _serverPort = value; OnPropertyChanged(); OnPropertyChanged(nameof(BaseUrl)); }
    }

    private bool _useHttps = true;
    public bool UseHttps
    {
        get => _useHttps;
        set { if (_useHttps != value) IsConnectionValid = false; _useHttps = value; OnPropertyChanged(); OnPropertyChanged(nameof(BaseUrl)); }
    }

    private string _connectionStatus = "Not tested";
    public string ConnectionStatus
    {
        get => _connectionStatus;
        set { _connectionStatus = value; OnPropertyChanged(); }
    }

    private string _certificateStatus = "No custom certificate imported";
    public string CertificateStatus
    {
        get => _certificateStatus;
        set { _certificateStatus = value; OnPropertyChanged(); }
    }

    private string _expectedCertificateSha256 = string.Empty;
    public string ExpectedCertificateSha256
    {
        get => _expectedCertificateSha256;
        set { _expectedCertificateSha256 = value; OnPropertyChanged(); }
    }

    private string _enrollmentCode = string.Empty;
    /// <summary>
    /// Optional Admin-issued enrollment code (XXXX-XXXX-XXXX). With a valid code the server approves this PC at registration;
    /// without one an administrator approves it in Device Approval. It is unrelated to the certificate pairing code.
    /// </summary>
    public string EnrollmentCode
    {
        get => _enrollmentCode;
        set { _enrollmentCode = value; OnPropertyChanged(); }
    }

    private X509Certificate2? _fetchedCertificate;
    private string _fetchedCertificateText = "Easiest: enter the server name and port above, choose 'Get certificate from server', then type the pairing code shown on the Admin PC.";
    /// <summary>What the server presented (not trusted yet): subject, names, validity. The operator compares the pairing code.</summary>
    public string FetchedCertificateText
    {
        get => _fetchedCertificateText;
        set { _fetchedCertificateText = value; OnPropertyChanged(); }
    }

    private bool _certificateTrustAuthorized;
    public bool CertificateTrustAuthorized
    {
        get => _certificateTrustAuthorized;
        set { _certificateTrustAuthorized = value; OnPropertyChanged(); }
    }

    private bool _isConnectionValid;
    public bool IsConnectionValid
    {
        get => _isConnectionValid;
        set { _isConnectionValid = value; OnPropertyChanged(); UpdateNavState(); }
    }

    public string MachineName { get; } = Environment.MachineName;
    private string _displayName = Environment.MachineName;
    public string DisplayName
    {
        get => _displayName;
        set { _displayName = value; OnPropertyChanged(); }
    }

    public string OperatingSystem { get; } = $"{Environment.OSVersion} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})";

    private string? _publicKeyPem;
    private string? _hardwareFingerprint;
    private string? _certificateSerial;
    private string? _certificateSubject;
    private NetworkInterfaceDto? _primaryInterface;
    private bool _identityReady;
    private GamingCafe.ClientAgent.Security.DeviceIdentityManager? _identityManager;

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

    private string _thumbprint = string.Empty;
    public string Thumbprint
    {
        get => _thumbprint;
        set { _thumbprint = value; OnPropertyChanged(); }
    }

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

    private string _statusMessage = string.Empty;
    public string StatusMessage
    {
        get => _statusMessage;
        set { _statusMessage = value; OnPropertyChanged(); }
    }

    private string _identityPreservationNotice = string.Empty;
    public string IdentityPreservationNotice
    {
        get => _identityPreservationNotice;
        set { _identityPreservationNotice = value; OnPropertyChanged(); }
    }

    private string _installPlan = string.Empty;
    /// <summary>Fresh install / upgrade from X to Y / repair / refused downgrade, detected before anything changes.</summary>
    public string InstallPlan
    {
        get => _installPlan;
        set { _installPlan = value; OnPropertyChanged(); }
    }

    private IReadOnlyList<PrerequisiteResult> _prerequisites = Array.Empty<PrerequisiteResult>();
    /// <summary>Windows version/edition, architecture, privileges, disk, runtime, pending restart, existing install, rollback.</summary>
    public IReadOnlyList<PrerequisiteResult> Prerequisites
    {
        get => _prerequisites;
        private set
        {
            _prerequisites = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PrerequisitesPassed));
            OnPropertyChanged(nameof(PrerequisiteSummary));
            UpdateNavState();
        }
    }

    public bool PrerequisitesPassed => _prerequisites.Count > 0 && SetupPrerequisites.CanInstall(_prerequisites);

    public string PrerequisiteSummary => _prerequisites.Count == 0
        ? "Checking this PC..."
        : PrerequisitesPassed
            ? (_prerequisites.Any(r => r.Status == PrerequisiteStatus.Warning)
                ? "This PC can be installed. Review the warnings above."
                : "All prerequisites passed.")
            : "Installation is blocked until every FAIL above is resolved. Fix it, then choose Re-check.";

    /// <summary>Captures and evaluates the prerequisites again; returns whether installation may proceed.</summary>
    public bool RefreshPrerequisites()
    {
        try
        {
            Prerequisites = SetupPrerequisites.Evaluate(SetupPrerequisites.Capture(),
                Version.TryParse(SetupVersion, out var v) ? v : new Version(0, 0));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Prerequisites = new[] { new PrerequisiteResult("Prerequisite check", PrerequisiteStatus.Fail, $"The check could not run: {ex.Message}") };
        }
        return PrerequisitesPassed;
    }

    public string SetupTitle => $"GamingCafe Client Setup {SetupVersion}";

    private string _installProgressText = "Waiting to start installation...";
    public string InstallProgressText
    {
        get => _installProgressText;
        set { _installProgressText = value; OnPropertyChanged(); }
    }

    private bool _installFailed;
    /// <summary>Shows the progress message in red instead of green.</summary>
    public bool InstallFailed
    {
        get => _installFailed;
        set { _installFailed = value; OnPropertyChanged(); }
    }

    // Kept across retries: a PC that had a device identity when setup started must still have it when setup finishes.
    private bool _hadIdentity;

    private string _healthCheckSummary = "Pending installation.";
    public string HealthCheckSummary
    {
        get => _healthCheckSummary;
        set { _healthCheckSummary = value; OnPropertyChanged(); }
    }

    private string _maintenancePassword = string.Empty;
    public string MaintenancePassword
    {
        get => _maintenancePassword;
        set { _maintenancePassword = value; OnPropertyChanged(); }
    }

    private string _maintenanceHint = "Required to unlock kiosk mode offline for technician maintenance.";
    public string MaintenanceHint
    {
        get => _maintenanceHint;
        set { _maintenanceHint = value; OnPropertyChanged(); }
    }

    private bool _needsRecoveryVerification;
    public bool NeedsRecoveryVerification
    {
        get => _needsRecoveryVerification;
        set { _needsRecoveryVerification = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanFinishStaged)); }
    }

    private bool _lockScreenActive;
    public bool LockScreenActive
    {
        get => _lockScreenActive;
        set { _lockScreenActive = value; OnPropertyChanged(); }
    }

    // ---- Windows kiosk policy (R03.05) -------------------------------------------------------------------------------------
    // Never applied automatically: the administrator ticks the authorization box, and the box is cleared after every action
    // so each apply or revert needs a fresh, explicit authorization.
    private bool _kioskPolicyAuthorized;
    public bool KioskPolicyAuthorized
    {
        get => _kioskPolicyAuthorized;
        set { _kioskPolicyAuthorized = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); }
    }

    private string _kioskPolicyStatusText = "Not checked";
    public string KioskPolicyStatusText
    {
        get => _kioskPolicyStatusText;
        set { _kioskPolicyStatusText = value; OnPropertyChanged(); }
    }

    private string _kioskPolicyMessage = string.Empty;
    public string KioskPolicyMessage
    {
        get => _kioskPolicyMessage;
        set { _kioskPolicyMessage = value; OnPropertyChanged(); }
    }

    private bool _kioskPolicyAnyApplied;
    public bool KioskPolicyAnyApplied
    {
        get => _kioskPolicyAnyApplied;
        set { _kioskPolicyAnyApplied = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); }
    }

    private bool _kioskPolicyCanForceRemove;
    public bool KioskPolicyCanForceRemove
    {
        get => _kioskPolicyCanForceRemove;
        set { _kioskPolicyCanForceRemove = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); }
    }

    private CancellationTokenSource? _recoveryWatchCts;

    public bool CanFinishStaged => IsStep3 && NeedsRecoveryVerification && !IsBusy;

    private bool _installSucceeded;
    public bool InstallSucceeded
    {
        get => _installSucceeded;
        set { _installSucceeded = value; OnPropertyChanged(); UpdateNavState(); }
    }

    private bool _isBusy;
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
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool CanGoBack => CurrentStep == 2 && !IsBusy;
    public bool CanGoNext => CurrentStep == 1 && !IsBusy && PrerequisitesPassed;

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

    public ICommand NextCommand { get; }
    public ICommand RecheckPrerequisitesCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand ImportCertificateCommand { get; }
    public ICommand FetchServerCertificateCommand { get; }
    public ICommand TrustFetchedCertificateCommand { get; }
    public ICommand ImportEmbeddedCertificateCommand { get; }
    public ICommand TestConnectionCommand { get; }
    public ICommand RegisterDeviceCommand { get; }
    public ICommand CheckApprovalCommand { get; }
    public ICommand InstallClientCommand { get; }
    public ICommand GenerateMaintenancePasswordCommand { get; }
    public ICommand LaunchLockScreenVerifyCommand { get; }
    public ICommand ActivateKioskProtectionCommand { get; }
    public ICommand FinishStagedCommand { get; }
    public ICommand ApplyKioskPolicyCommand { get; }
    public ICommand RevertKioskPolicyCommand { get; }
    public ICommand ForceRemoveKioskPolicyCommand { get; }
    public ICommand FinishCommand { get; }

    public MainViewModel()
    {
        NextCommand = new RelayCommand(() => { if (CanGoNext) CurrentStep = 2; }, () => CanGoNext);
        BackCommand = new RelayCommand(() => { if (CanGoBack) CurrentStep = 1; }, () => CanGoBack);
        RecheckPrerequisitesCommand = new RelayCommand(() => RefreshPrerequisites(), () => CurrentStep == 1 && !IsBusy);
        ImportCertificateCommand = new RelayCommand(ImportPublicCertificate, () => !IsBusy);
        FetchServerCertificateCommand = new RelayCommand(async () => await FetchServerCertificateAsync(), () => !IsBusy);
        TrustFetchedCertificateCommand = new RelayCommand(TrustFetchedCertificate, () => !IsBusy && _fetchedCertificate is not null);
        ImportEmbeddedCertificateCommand = new RelayCommand(ImportEmbeddedCertificate, () => !IsBusy && InstallerService.HasEmbeddedServerTrustCertificate());
        TestConnectionCommand = new RelayCommand(async () => await TestConnectionAsync(), () => !IsBusy);
        RegisterDeviceCommand = new RelayCommand(async () => await RegisterDeviceAsync(), () => !IsBusy);
        CheckApprovalCommand = new RelayCommand(async () => await CheckApprovalStatusAsync(), () => !IsBusy && BackendDeviceId != Guid.Empty);
        InstallClientCommand = new RelayCommand(async () => await InstallClientAsync(), () => !IsBusy);
        GenerateMaintenancePasswordCommand = new RelayCommand(GenerateMaintenancePassphrase, () => !IsBusy);
        LaunchLockScreenVerifyCommand = new RelayCommand(async () => await LaunchLockScreenForVerificationAsync(), () => !IsBusy);
        ActivateKioskProtectionCommand = new RelayCommand(async () => await ActivateKioskProtectionAsync(), () => !IsBusy);
        FinishStagedCommand = new RelayCommand(FinishAsStagedOnly, () => CanFinishStaged);
        ApplyKioskPolicyCommand = new RelayCommand(async () => await ApplyKioskPolicyAsync(), () => IsStep4 && !IsBusy && KioskPolicyAuthorized);
        RevertKioskPolicyCommand = new RelayCommand(async () => await RevertKioskPolicyAsync(forceRemove: false), () => IsStep4 && !IsBusy && KioskPolicyAuthorized && KioskPolicyAnyApplied);
        ForceRemoveKioskPolicyCommand = new RelayCommand(async () => await RevertKioskPolicyAsync(forceRemove: true), () => IsStep4 && !IsBusy && KioskPolicyAuthorized && KioskPolicyCanForceRemove);
        FinishCommand = new RelayCommand(FinishSetup, () => !IsBusy);

        LoadInitialData();
        if (_prerequisites.Count == 0) RefreshPrerequisites();
    }

    private void UpdateNavState()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(IsStep4));
        OnPropertyChanged(nameof(CanFinishStaged));
        CommandManager.InvalidateRequerySuggested();
    }

    private void LoadInitialData()
    {
        try
        {
            if (InstallerService.HasEmbeddedServerTrustCertificate())
                CertificateStatus = "A public certificate is included. A validly signed site installer verifies and installs it automatically when you test HTTPS; otherwise enter its independently verified SHA-256 fingerprint and authorize trust.";

            // A site installer supplies defaults only. Upgrades retain the existing endpoint.
            if (!File.Exists(ConfigPath))
            {
                try
                {
                    var site = InstallerService.ReadEmbeddedSiteConnection();
                    if (site is not null) { ServerIp = site.ServerHost; ServerPort = site.ServerPort.ToString(); }
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException)
                {
                    StatusMessage = "The embedded site connection is invalid; enter the approved server address manually.";
                }
            }

            // Read-only detection first, so the operator sees what Install will do before anything changes.
            InstallPlan = InstallerService.DescribeInstallPlan(InstallerService.DetectExistingInstallation(),
                Version.TryParse(SetupVersion, out var setupVersion) ? setupVersion : new Version(0, 0));
            IdentityPreservationNotice = InstallPlan;
            RefreshPrerequisites();
            Directory.CreateDirectory(StorageDir);
            bool existingCred = File.Exists(Path.Combine(StorageDir, "maintenance", "credential.bin"));
            MaintenanceHint = existingCred
                ? "Existing maintenance credential found (leave blank to keep current password, or enter a new 16+ char password to rotate)."
                : "Enter or generate a 16+ character emergency maintenance password before activating LockScreen enforcement.";

            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up &&
                                     n.NetworkInterfaceType != NetworkInterfaceType.Loopback);
            if (nic != null)
            {
                string mac = nic.GetPhysicalAddress().ToString();
                PrimaryMac = mac.Length == 12
                    ? string.Join(":", Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2)))
                    : mac;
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
            _identityManager = manager;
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
            using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(identity.CertificateBase64));
            LoadCertificateDetails(certificate);
            _identityReady = true;

            if (File.Exists(ConfigPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
                if (doc.RootElement.TryGetProperty("ServerHost", out var h)) ServerIp = h.GetString() ?? ServerIp;
                if (doc.RootElement.TryGetProperty("ServerPort", out var p) && p.TryGetInt32(out var port))
                    ServerPort = port.ToString();
                if (doc.RootElement.TryGetProperty("UseHttps", out var s)) UseHttps = s.GetBoolean();
                if (doc.RootElement.TryGetProperty("DisplayName", out var name)) DisplayName = name.GetString() ?? MachineName;
                if (doc.RootElement.TryGetProperty("BackendDeviceId", out var b) && b.TryGetGuid(out var bg))
                {
                    BackendDeviceId = bg;
                    RegistrationStatus = "REGISTERED";
                }
            }
        }
        catch (InvalidDataException)
        {
            StatusMessage = "This Agent identity requires supervised administrator re-enrollment. Existing files were preserved.";
        }
        catch
        {
            StatusMessage = "Setup could not read existing identity/configuration details.";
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

    private void ImportPublicCertificate()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Public X.509 Certificate (*.cer)|*.cer",
            Title = "Select Server Public Trust Certificate (.cer)"
        };
        if (dialog.ShowDialog() != true) return;

        var (ok, msg, _) = InstallerService.InstallPublicTrustCertificate(dialog.FileName, ExpectedCertificateSha256, CertificateTrustAuthorized, ServerIp.Trim());
        CertificateStatus = msg;
        StatusMessage = msg;
        if (ok) { CertificateTrustAuthorized = false; _ = TestConnectionAsync(); }
    }

    /// <summary>Reads (does not trust) the certificate the server presents, so no .cer file has to be copied to this PC.</summary>
    public async Task FetchServerCertificateAsync()
    {
        if (IsBusy) return;
        if (!int.TryParse(ServerPort, out var port))
        {
            FetchedCertificateText = "Enter a valid HTTPS port first.";
            return;
        }
        IsBusy = true;
        try
        {
            FetchedCertificateText = "Reading the server certificate (nothing is trusted yet)...";
            var (cert, message) = await InstallerService.FetchServerCertificateAsync(ServerIp.Trim(), port);
            _fetchedCertificate?.Dispose();
            _fetchedCertificate = cert;
            if (cert is null) { FetchedCertificateText = message; return; }
            var names = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>()
                .SelectMany(e => e.EnumerateDnsNames().Concat(e.EnumerateIPAddresses().Select(ip => ip.ToString())));
            FetchedCertificateText =
                $"{message} Not trusted yet.\n" +
                $"Issued to: {cert.GetNameInfo(X509NameType.SimpleName, false)}   Names: {string.Join(", ", names)}   Valid until: {cert.NotAfter:yyyy-MM-dd}\n" +
                "Type the pairing code shown on the Admin PC into the box above and choose 'Trust server'. " +
                "If the Admin PC shows a different code, do not continue: you may not be talking to your server.";
        }
        finally { IsBusy = false; }
    }

    private void TrustFetchedCertificate()
    {
        if (_fetchedCertificate is null) return;
        var (ok, msg, _) = InstallerService.InstallFetchedServerCertificate(_fetchedCertificate, ExpectedCertificateSha256, ServerIp.Trim());
        CertificateStatus = msg;
        StatusMessage = msg;
        if (ok)
        {
            FetchedCertificateText = "Server certificate trusted after the pairing code matched. Testing HTTPS...";
            _ = TestConnectionAsync();
        }
    }

    private void ImportEmbeddedCertificate()
    {
        var (ok, msg, _) = InstallerService.InstallEmbeddedPublicTrustCertificate(ExpectedCertificateSha256, CertificateTrustAuthorized, ServerIp.Trim());
        CertificateStatus = msg;
        StatusMessage = msg;
        if (ok) { CertificateTrustAuthorized = false; _ = TestConnectionAsync(); }
    }

    public async Task TestConnectionAsync()
    {
        if (IsBusy) return;
        var baseUrl = BaseUrl;
        if (baseUrl.Length == 0)
        {
            ConnectionStatus = "Invalid server address";
            IsConnectionValid = false;
            StatusMessage = "Enter a valid server hostname or IP address and port (1 - 65535).";
            return;
        }

        if (InstallerService.HasEmbeddedServerTrustCertificate() && !CertificateTrustAuthorized)
        {
            // An approved site installer provisions its own certificate: no typing or importing on each gaming PC.
            var automatic = InstallerService.TryAutomaticEmbeddedTrust(ServerIp.Trim());
            if (automatic.Attempted)
            {
                CertificateStatus = automatic.Message;
                if (!automatic.Succeeded) { IsConnectionValid = false; ConnectionStatus = "Certificate verification failed"; StatusMessage = automatic.Message; return; }
            }
        }
        if (InstallerService.HasEmbeddedServerTrustCertificate() && CertificateTrustAuthorized)
        {
            var (ok, message, _) = InstallerService.InstallEmbeddedPublicTrustCertificate(ExpectedCertificateSha256, true, ServerIp.Trim());
            CertificateStatus = message;
            CertificateTrustAuthorized = false;
            if (!ok) { IsConnectionValid = false; ConnectionStatus = "Certificate verification failed"; StatusMessage = message; return; }
        }

        IsBusy = true;
        IsConnectionValid = false;
        ConnectionStatus = "Connecting...";
        StatusMessage = "Verifying DNS, HTTPS TLS chain, and API health...";

        try
        {
            var endpoint = new Uri(baseUrl);
            using var dnsTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var addresses = await Dns.GetHostAddressesAsync(endpoint.IdnHost, dnsTimeout.Token);
            if (addresses.Length == 0) throw new InvalidOperationException("DNS returned no server addresses.");

            using var tcp = new TcpClient();
            using var tcpTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(addresses, endpoint.Port, tcpTimeout.Token);

            using var health = await _http.GetAsync($"{baseUrl}/api/health");
            var res = health.IsSuccessStatusCode
                ? await health.Content.ReadFromJsonAsync<ServerHealthResponseDto>()
                : null;
            if (res is null || !res.DatabaseConnected || res.Status != "Healthy")
                throw new InvalidOperationException("Server HTTPS responded, but API health or PostgreSQL is unavailable.");

            using var hub = await _http.PostAsync($"{baseUrl}/hubs/agent/negotiate?negotiateVersion=1", null);
            if (hub.StatusCode != HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("SignalR agent hub check did not return the expected authentication challenge.");

            ConnectionStatus = $"Trusted TLS OK (Server v{res.Version}, DB: OK)";
            IsConnectionValid = true;
            StatusMessage = "Server TLS certificate, health API, and SignalR route verified cleanly.";
            if (BackendDeviceId != Guid.Empty)
                await RefreshApprovalStatusInternalAsync(baseUrl);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            StatusMessage = "TLS validation failed. Verify the server name and independently approved certificate before authorizing trust.";
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain)
        {
            StatusMessage = "Server hostname could not be resolved. Verify LAN DNS or enter the server LAN IP.";
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
        }
        catch
        {
            StatusMessage = "Connection test failed. Verify server host, port, and LAN firewall settings.";
        }
        finally
        {
            if (!IsConnectionValid) ConnectionStatus = "Connection failed";
            IsBusy = false;
        }
    }

    public async Task RegisterDeviceAsync()
    {
        if (IsBusy) return;
        var baseUrl = BaseUrl;
        if (baseUrl.Length == 0)
        {
            StatusMessage = "Enter a valid server hostname/IP and port first.";
            return;
        }

        if (!IsConnectionValid)
        {
            StatusMessage = "Verify the current trusted HTTPS server connection before registration.";
            return;
        }

        var displayName = DisplayName.Trim();
        if (displayName.Length is 0 or > 100)
        {
            StatusMessage = "Enter a station display name (1 - 100 characters).";
            return;
        }

        if (!_identityReady || string.IsNullOrWhiteSpace(DeviceCode) || _publicKeyPem is null)
        {
            StatusMessage = "Local device identity is incomplete. Run repair/recovery before enrolling.";
            return;
        }

        IsBusy = true;
        StatusMessage = "Checking server registration state...";

        try
        {
            if (BackendDeviceId != Guid.Empty)
            {
                var currentStatus = await PollStatusFromServerAsync(baseUrl);
                if (currentStatus != null)
                {
                    if (currentStatus.RegistrationStatus == RegistrationStatuses.Revoked)
                    {
                        RegistrationStatus = RegistrationStatuses.Revoked;
                        StatusMessage = "This station is REVOKED on the server. Click 'Authorize re-enrollment' on Admin Dashboard first, then click 'Submit Registration'.";
                        return;
                    }

                    bool unlockedReenrollment = currentStatus.ReenrollmentAuthorized ||
                        (currentStatus.RegistrationStatus == RegistrationStatuses.Pending &&
                         currentStatus.CredentialStatus == CredentialStatuses.Revoked);
                    if (unlockedReenrollment && _identityManager != null)
                    {
                        StatusMessage = "Re-enrollment authorized; generating fresh workstation certificate...";
                        await _identityManager.RotateForReenrollmentAsync();
                        var rotated = _identityManager.Identity;
                        Thumbprint = rotated.CertificateThumbprint;
                        using var rotatedCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(rotated.CertificateBase64));
                        LoadCertificateDetails(rotatedCert);
                    }
                }
            }

            StatusMessage = "Submitting station registration to server...";
            var regDto = new DeviceRegistrationRequestDto
            {
                DeviceCode = DeviceCode,
                DisplayName = displayName,
                Hostname = MachineName,
                HardwareFingerprintHash = _hardwareFingerprint,
                AgentVersion = SetupVersion,
                CertificateThumbprint = Thumbprint,
                CertificateSerialNumber = _certificateSerial,
                CertificateSubject = _certificateSubject,
                PublicKeyPem = _publicKeyPem,
                EnrollmentCode = string.IsNullOrWhiteSpace(EnrollmentCode) ? null : EnrollmentCode.Trim(),
                NetworkInterfaces = _primaryInterface is { } primary ? [primary] : []
            };

            using var res = await _http.PostAsJsonAsync($"{baseUrl}/api/devices/register", regDto);
            if (!res.IsSuccessStatusCode)
            {
                StatusMessage = res.StatusCode == HttpStatusCode.Conflict
                    ? "Device code is revoked or bound to another key. Click 'Authorize re-enrollment' in Admin Dashboard first, then retry."
                    : $"Registration failed (HTTP {(int)res.StatusCode}). Verify Server TLS and endpoint.";
                return;
            }

            var body = await res.Content.ReadFromJsonAsync<DeviceRegistrationResponseDto>();
            if (body is null || body.BackendDeviceId == Guid.Empty)
            {
                StatusMessage = "Unexpected registration response from server.";
                return;
            }

            BackendDeviceId = body.BackendDeviceId;
            RegistrationStatus = body.RegistrationStatus;
            DisplayName = displayName;
            SaveConfig();
            StatusMessage = body.RegistrationStatus == RegistrationStatuses.Approved
                ? "Station is approved! Click 'Install & Verify Client' to deploy the service."
                : "Registration submitted (PENDING). Approve on Admin Dashboard, then click 'Refresh Approval' or 'Install & Verify Client'.";
        }
        catch
        {
            StatusMessage = "Could not reach registration endpoint. Verify HTTPS connection and retry.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task CheckApprovalStatusAsync()
    {
        if (IsBusy || BackendDeviceId == Guid.Empty) return;
        var baseUrl = BaseUrl;
        if (baseUrl.Length == 0)
        {
            StatusMessage = "Enter a valid server hostname/IP and port first.";
            return;
        }

        IsBusy = true;
        StatusMessage = "Checking approval status with server...";
        try
        {
            var polled = await RefreshApprovalStatusInternalAsync(baseUrl);
            if (!polled)
                StatusMessage = "Could not poll approval status.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<DeviceApprovalStatusDto?> PollStatusFromServerAsync(string baseUrl)
    {
        try
        {
            var url = $"{baseUrl}/api/devices/status/poll?deviceId={BackendDeviceId}&deviceCode={Uri.EscapeDataString(DeviceCode)}";
            return await _http.GetFromJsonAsync<DeviceApprovalStatusDto>(url);
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> RefreshApprovalStatusInternalAsync(string baseUrl)
    {
        var status = await PollStatusFromServerAsync(baseUrl);
        if (status == null) return false;

        bool reenrollmentAuthorized = status.ReenrollmentAuthorized ||
            (status.RegistrationStatus == RegistrationStatuses.Pending &&
             status.CredentialStatus == CredentialStatuses.Revoked);
        if (status.RegistrationStatus == RegistrationStatuses.Approved)
        {
            RegistrationStatus = status.RegistrationStatus;
            StatusMessage = "Approved and credential active! Ready to install Client Suite.";
        }
        else if (reenrollmentAuthorized)
        {
            RegistrationStatus = "REENROLLMENT_AUTHORIZED (PENDING)";
            StatusMessage = "Controlled re-enrollment authorized by Admin! Click 'Submit Registration' to issue a new station key and request approval.";
        }
        else if (status.RegistrationStatus == RegistrationStatuses.Revoked)
        {
            RegistrationStatus = status.RegistrationStatus;
            StatusMessage = "This station is REVOKED. Authorize re-enrollment in Admin Dashboard -> Device Approval -> Rejected and Revoked, then click 'Refresh Approval'.";
        }
        else
        {
            RegistrationStatus = status.RegistrationStatus;
            StatusMessage = $"Current server status: {status.RegistrationStatus} (Credential: {status.CredentialStatus}).";
        }

        return true;
    }

    public async Task InstallClientAsync()
    {
        if (IsBusy) return;
        if (BaseUrl.Length == 0 || !int.TryParse(ServerPort, out var port))
        {
            StatusMessage = "Enter a valid server IP/hostname and HTTPS port before installing.";
            return;
        }
        if (!IsConnectionValid)
        {
            StatusMessage = "Verify the trusted HTTPS server connection before installing the Client service.";
            return;
        }
        // The PC may have changed since the first page (disk filled, another installer ran): check again right before installing.
        if (!RefreshPrerequisites())
        {
            StatusMessage = "A prerequisite now fails: " + string.Join(" ", Prerequisites.Where(r => r.Status == PrerequisiteStatus.Fail).Select(r => r.Line));
            return;
        }
        string pendingMaintPassword = MaintenancePassword;
        if (!string.IsNullOrEmpty(pendingMaintPassword) && (pendingMaintPassword.Length < 16 || pendingMaintPassword.Length > 128))
        {
            StatusMessage = "Maintenance password must contain between 16 and 128 characters (or leave empty if already provisioned).";
            return;
        }
        if (string.IsNullOrEmpty(pendingMaintPassword) && !File.Exists(Path.Combine(StorageDir, "maintenance", "credential.bin")))
        {
            // Without a recovery credential the service never starts the Lock Screen (and its session timer), and recovery
            // verification and enforcement activation are impossible. Require it here instead of finishing half-installed.
            StatusMessage = "This PC has no maintenance (recovery) password yet. Enter or generate one (16-128 characters) and record it securely before installing.";
            return;
        }

        if (!SaveConfig()) return;

        CurrentStep = 3;
        IsBusy = true;
        InstallSucceeded = false;
        InstallFailed = false;
        NeedsRecoveryVerification = false;
        _hadIdentity |= File.Exists(Path.Combine(StorageDir, "identity.bin"));
        StopRecoveryWatch();
        InstallProgressText = "Preparing single-file installer payload...";
        HealthCheckSummary = "Installing Client Agent Service and LockScreen Companion...";

        try
        {
            var result = await InstallerService.InstallAndVerifyAsync(
                ServerIp.Trim(),
                port,
                msg => InstallProgressText = msg);

            if (!result.Succeeded)
            {
                ReportInstallFailure(result.Summary);
                HealthCheckSummary = FormatHealthSummary(result.Health ?? InstallerService.ReadClientHealthState());
                return;
            }

            if (!string.IsNullOrEmpty(pendingMaintPassword))
            {
                InstallProgressText = "Provisioning protected offline maintenance recovery password...";
                var prov = await InstallerService.ProvisionMaintenancePasswordAsync(pendingMaintPassword);
                if (!prov.Succeeded)
                {
                    ReportInstallFailure(prov.Message);
                    HealthCheckSummary = FormatHealthSummary(InstallerService.ReadClientHealthState());
                    return;
                }
                MaintenancePassword = string.Empty;
                MaintenanceHint = "Maintenance recovery password provisioned and protected cleanly.";
            }

            var health = InstallerService.ReadClientHealthState(_hadIdentity);
            if (!health.EnforcementEnabled)
            {
                InstallProgressText = "Requesting Agent service to start LockScreen Companion in console session...";
                var stagedLaunch = await InstallerService.RequestStagedLockScreenLaunchAsync();
                if (!stagedLaunch.Succeeded)
                {
                    health = InstallerService.ReadClientHealthState(_hadIdentity);
                    LockScreenActive = health.LockScreenRunning;
                    HealthCheckSummary = FormatHealthSummary(health);
                    NeedsRecoveryVerification = true;
                    ReportInstallFailure($"Client service was installed, but LockScreen staging failed: {stagedLaunch.Message} " +
                        "Keep the workstation supervised and retry LockScreen verification before treating the installation as operational.");
                    StartRecoveryWatch();
                    return;
                }
                for (int i = 0; i < 16; i++)
                {
                    await Task.Delay(500);
                    health = InstallerService.ReadClientHealthState(_hadIdentity);
                    if (health.LockScreenRunning) break;
                }
            }
            else
            {
                for (int i = 0; i < 12; i++)
                {
                    health = InstallerService.ReadClientHealthState(_hadIdentity);
                    if (health.LockScreenRunning) break;
                    await Task.Delay(500);
                }
            }

            if (BackendDeviceId != Guid.Empty)
                await RefreshApprovalStatusInternalAsync(BaseUrl);

            LockScreenActive = health.LockScreenRunning;
            HealthCheckSummary = FormatHealthSummary(health);

            if (health.EnforcementEnabled)
            {
                NeedsRecoveryVerification = false;
                CompleteInstall(health, health.LockScreenRunning
                    ? "Client Suite installed, LockScreen is running in console session, and kiosk protection is active."
                    : "Service installed with persistent enforcement enabled. Wait a moment for active console desktop login if LockScreen has not appeared yet.");
            }
            else
            {
                NeedsRecoveryVerification = true;
                InstallProgressText = health.LockScreenRunning
                    ? "LockScreen Companion is running! Test Admin Recovery -> Close & Relock on the LockScreen (or click Activate after testing); kiosk protection activates automatically once recovery completes."
                    : "Agent service installed in STAGED mode. Launch LockScreen preview, complete Admin Recovery -> Close & Relock, and activate kiosk protection below.";
                StartRecoveryWatch();
            }
        }
        catch (Exception ex)
        {
            ReportInstallFailure($"Installation failed: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            UpdateNavState();
        }
    }

    private void ReportInstallFailure(string message)
    {
        InstallFailed = true;
        InstallSucceeded = false;
        InstallProgressText = message;
    }

    /// <summary>The only way to the completion page: any failed mandatory check keeps setup here and says which.</summary>
    private void CompleteInstall(ClientHealthState health, string message)
    {
        var failed = InstallerService.FailedMandatoryChecks(health);
        if (failed.Count > 0)
        {
            ReportInstallFailure($"Installation is NOT complete: {string.Join("; ", failed)}. Fix the cause and use Retry Install.");
            return;
        }
        StopRecoveryWatch();
        InstallFailed = false;
        InstallSucceeded = true;
        InstallProgressText = message;
        CurrentStep = 4;
    }

    private void GenerateMaintenancePassphrase()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789!@#$-";
        var chars = new char[20];
        var bytes = RandomNumberGenerator.GetBytes(chars.Length);
        for (int i = 0; i < chars.Length; i++)
            chars[i] = alphabet[bytes[i] % alphabet.Length];
        MaintenancePassword = new string(chars);
        MaintenanceHint = "Generated 20-character recovery passphrase — record it securely before installing!";
    }

    private async Task LaunchLockScreenForVerificationAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        InstallFailed = false;
        InstallProgressText = "Requesting interactive LockScreen launch for verification...";
        try
        {
            var req = await InstallerService.RequestStagedLockScreenLaunchAsync();
            if (!req.Succeeded)
            {
                ReportInstallFailure(req.Message);
                return;
            }
            for (int i = 0; i < 16; i++)
            {
                await Task.Delay(500);
                var h = InstallerService.ReadClientHealthState();
                HealthCheckSummary = FormatHealthSummary(h);
                if (h.LockScreenRunning)
                {
                    LockScreenActive = true;
                    InstallProgressText = "LockScreen started in interactive console session! Test 'Admin Recovery' on it, unlock with your password, then click 'Close & Relock'.";
                    return;
                }
            }
            InstallProgressText = "Staged LockScreen launch requested; ensure a Windows user desktop session is active (not RDP disconnect/login screen) and verify Agent logs.";
        }
        finally
        {
            IsBusy = false;
            UpdateNavState();
        }
    }

    private async Task ActivateKioskProtectionAsync()
    {
        if (IsBusy) return;
        StopRecoveryWatch();
        IsBusy = true;
        InstallFailed = false;
        try
        {
            var enable = await InstallerService.EnableVerifiedLockScreenAsync();
            var h = InstallerService.ReadClientHealthState(_hadIdentity);
            HealthCheckSummary = FormatHealthSummary(h);
            if (!enable.Succeeded)
            {
                ReportInstallFailure(enable.Message + " (Open LockScreen -> Admin Recovery -> Maintenance Password -> Close & Relock first.)");
                StartRecoveryWatch();
                return;
            }

            for (int i = 0; i < 12 && !h.LockScreenRunning; i++)
            {
                await Task.Delay(500);
                h = InstallerService.ReadClientHealthState(_hadIdentity);
            }
            HealthCheckSummary = FormatHealthSummary(h);
            NeedsRecoveryVerification = false;
            LockScreenActive = h.LockScreenRunning;
            CompleteInstall(h, "Recovery verified and persistent LockScreen enforcement activated!");
        }
        finally
        {
            IsBusy = false;
            UpdateNavState();
        }
    }

    private void RefreshKioskPolicyState()
    {
        var status = KioskPolicyService.ReadStatus();
        KioskPolicyAnyApplied = status.AnyApplied;
        KioskPolicyStatusText = KioskPolicyService.Describe(status);
    }

    private async Task ApplyKioskPolicyAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            // The Agent's own report, read now: a cached "healthy" from earlier in the wizard is not enough to restrict a PC.
            var health = InstallerService.ReadClientHealthState();
            var result = await KioskPolicyService.ApplyAsync(KioskPolicyAuthorized, health.Protection);
            KioskPolicyMessage = result.Message;
            KioskPolicyCanForceRemove = result.CanForceRemove;
            RefreshKioskPolicyState();
            HealthCheckSummary = FormatHealthSummary(InstallerService.ReadClientHealthState());
        }
        finally
        {
            KioskPolicyAuthorized = false;
            IsBusy = false;
            UpdateNavState();
        }
    }

    private async Task RevertKioskPolicyAsync(bool forceRemove)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var result = await KioskPolicyService.RevertAsync(forceRemove);
            KioskPolicyMessage = result.Message;
            KioskPolicyCanForceRemove = result.CanForceRemove;
            RefreshKioskPolicyState();
            HealthCheckSummary = FormatHealthSummary(InstallerService.ReadClientHealthState());
        }
        finally
        {
            KioskPolicyAuthorized = false;
            IsBusy = false;
            UpdateNavState();
        }
    }

    private void FinishAsStagedOnly()
    {
        var h = InstallerService.ReadClientHealthState(_hadIdentity);
        HealthCheckSummary = FormatHealthSummary(h) + "\nWARNING: Installed in STAGED mode only — kiosk LockScreen enforcement is INACTIVE until recovery verification completes.";
        CompleteInstall(h, "Agent installed in staged mode (LockScreen kiosk protection not yet active).");
    }

    private void StartRecoveryWatch()
    {
        StopRecoveryWatch();
        var cts = new CancellationTokenSource();
        _recoveryWatchCts = cts;
        _ = WatchRecoveryCompletionAsync(cts.Token);
    }

    private void StopRecoveryWatch()
    {
        _recoveryWatchCts?.Cancel();
        _recoveryWatchCts?.Dispose();
        _recoveryWatchCts = null;
    }

    private async Task WatchRecoveryCompletionAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && IsStep3 && NeedsRecoveryVerification)
            {
                await Task.Delay(1500, ct);
                if (IsBusy) continue;
                var health = InstallerService.ReadClientHealthState();
                HealthCheckSummary = FormatHealthSummary(health);
                LockScreenActive = health.LockScreenRunning;
                if (health.RecoveryVerified && !health.EnforcementEnabled)
                {
                    await ActivateKioskProtectionAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private string FormatHealthSummary(ClientHealthState health)
    {
        string enrollmentNote = BackendDeviceId == Guid.Empty
            ? "UNREGISTERED"
            : RegistrationStatus;
        return
            $"Agent Version: {health.DeployedAgentVersion ?? "Unknown"}  |  Service Running: {(health.ServiceRunning ? "YES" : "NO")}  |  " +
            $"LockScreen Running: {(health.LockScreenRunning ? "YES" : "NO")}\n" +
            $"Server Enrollment: {enrollmentNote}  |  Maintenance Credential: {(health.Protection is null ? "UNVERIFIED" : health.HasMaintenanceCredential ? "PROVISIONED" : "MISSING")}  |  " +
            $"Recovery Verified: {(health.Protection is null ? "UNVERIFIED" : health.RecoveryVerified ? "YES" : "PENDING")}  |  Kiosk Protection: {InstallerService.DescribeProtection(health)}\n" +
            $"Windows Kiosk Policy: {KioskPolicyService.Describe(KioskPolicyService.ReadStatus())}";
    }

    private bool SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(StorageDir);
            var config = File.Exists(ConfigPath)
                ? JsonNode.Parse(File.ReadAllText(ConfigPath))?.AsObject() ?? new JsonObject()
                : new JsonObject();
            // A registered PC has its server bound in the protected device identity. Its endpoint is changed by the installer
            // through the Agent's --set-endpoint migration (identity and approval kept), never by editing this file.
            var registered = config["BackendDeviceId"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var parsedId) && parsedId != Guid.Empty;
            if (!registered || config["ServerHost"] is null)
            {
                config["ServerHost"] = ServerIp.Trim();
                config["ServerPort"] = int.Parse(ServerPort);
            }
            config["UseHttps"] = UseHttps;
            config["DisplayName"] = DisplayName.Trim();
            if (BackendDeviceId != Guid.Empty) config["BackendDeviceId"] = BackendDeviceId.ToString();

            Services.AtomicConfigurationWriter.Write(ConfigPath,
                JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch
        {
            StatusMessage = "Could not save agent_config.json. Run Setup Wizard as Administrator.";
            return false;
        }
    }

    private void FinishSetup()
    {
        StopRecoveryWatch();
        System.Windows.Application.Current.Shutdown();
    }
}

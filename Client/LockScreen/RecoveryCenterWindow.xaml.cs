using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.Win32;

namespace GamingCafe.LockScreen;

public partial class RecoveryCenterWindow : Window
{
    private readonly LockScreenIpcClient _ipc;
    private readonly ApprovedStandaloneGameCatalog _catalog;
    private readonly LockScreenStateMachine _stateMachine;
    private readonly Action _exitCompanionCallback;
    private readonly RecoveryCenterService _recovery = new();
    private readonly List<GameCandidateEntry> _scannedGames = [];
    private Guid _authRequestId;
    private TaskCompletionSource<bool>? _authTcs;

    public RecoveryCenterWindow(
        LockScreenIpcClient ipc,
        ApprovedStandaloneGameCatalog catalog,
        LockScreenStateMachine stateMachine,
        Action exitCompanionCallback)
    {
        InitializeComponent();
        _ipc = ipc;
        _catalog = catalog;
        _stateMachine = stateMachine;
        _exitCompanionCallback = exitCompanionCallback;

        LoadSummaryUi();
        if (RecoveryCenterService.IsElevatedAdministrator() ||
            _stateMachine.UiState == CompanionUiState.Maintenance)
        {
            UnlockTabs(RecoveryCenterService.IsElevatedAdministrator() ? "WINDOWS ADMIN" : "MAINTENANCE AUTH");
        }
    }

    public void ReceiveMaintenanceAuthResult(Guid requestId, bool allowed)
    {
        if (requestId == _authRequestId)
            _authTcs?.TrySetResult(allowed);
    }

    private void ToggleAuthPassword(object sender, RoutedEventArgs e)
    {
        bool show = ChkShowPassword.IsChecked == true;
        if (show)
        {
            TxtAuthPasswordVisible.Text = TxtAuthPassword.Password;
            TxtAuthPassword.Clear();
        }
        else
        {
            TxtAuthPassword.Password = TxtAuthPasswordVisible.Text;
            TxtAuthPasswordVisible.Clear();
        }

        TxtAuthPassword.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        TxtAuthPasswordVisible.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UnlockTabs(string modeLabel)
    {
        AuthGatePanel.Visibility = Visibility.Collapsed;
        RecoveryTabs.Visibility = Visibility.Visible;
        TxtAuthBadge.Text = modeLabel;
        TxtAuthBadge.Foreground = new SolidColorBrush(Color.FromRgb(34, 197, 94));
        AuthBadge.Background = new SolidColorBrush(Color.FromArgb(38, 34, 197, 94));
        AuthBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(34, 197, 94));
        BtnExitCompanion.IsEnabled = RecoveryCenterService.IsElevatedAdministrator();
    }

    private void LoadSummaryUi()
    {
        var cfg = _recovery.LoadConfigSummary();
        TxtServerHost.Text = cfg.ServerHost;
        TxtServerPort.Text = cfg.ServerPort.ToString();
        var serviceStatus = RecoveryCenterService.QueryAgentServiceStatus();
        TxtIdentitySummary.Text =
            $"Station: {_stateMachine.PcName} | DeviceId: {(cfg.BackendDeviceId?.ToString() ?? "Not assigned")} | " +
            $"Agent Service: {serviceStatus} | Config: {(cfg.ConfigExists ? "Present" : "Missing")}";
        TxtFooterStatus.Text = $"Data Directory: {_recovery.DataDirectory}";
    }

    private async void BtnAuthenticate_Click(object sender, RoutedEventArgs e)
    {
        BtnAuthenticate.IsEnabled = false;
        TxtAuthError.Visibility = Visibility.Collapsed;

        var password = ChkShowPassword.IsChecked == true ? TxtAuthPasswordVisible.Text : TxtAuthPassword.Password;
        TxtAuthPassword.Clear();
        TxtAuthPasswordVisible.Clear();

        if (string.IsNullOrWhiteSpace(password))
        {
            TxtAuthError.Text = "Enter the provisioned Maintenance Password.";
            TxtAuthError.Visibility = Visibility.Visible;
            BtnAuthenticate.IsEnabled = true;
            return;
        }

        _authRequestId = Guid.NewGuid();
        _authTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var msg = new LockScreenIpcMessage
        {
            MessageType = "MAINTENANCE_AUTH",
            RequestId = _authRequestId,
            PayloadJson = JsonSerializer.Serialize(password)
        };

        try
        {
            bool sent = await _ipc.SendMessageAsync(msg);
            msg.PayloadJson = null;
            if (!sent)
            {
                TxtAuthError.Text = "Client Agent service IPC is disconnected.";
                TxtAuthError.Visibility = Visibility.Visible;
            }
            else if (!await _authTcs.Task.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                TxtAuthError.Text = "Maintenance password rejected or throttled.";
                TxtAuthError.Visibility = Visibility.Visible;
            }
            else
            {
                UnlockTabs("AUTHENTICATED");
                TxtFooterStatus.Text = "Recovery access authenticated cleanly.";
            }
        }
        catch (TimeoutException)
        {
            TxtAuthError.Text = "Timed out waiting for Agent verification.";
            TxtAuthError.Visibility = Visibility.Visible;
        }
        finally
        {
            _authTcs = null;
            BtnAuthenticate.IsEnabled = true;
        }
    }

    private async void BtnTestConnection_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(TxtServerPort.Text.Trim(), out int port))
        {
            TxtServerDiagnostics.Text = "Port must be numeric (1 - 65535).";
            return;
        }
        TxtServerDiagnostics.Text = "Testing HTTPS & TLS trust...";
        var res = await RecoveryCenterService.TestServerConnectionAsync(TxtServerHost.Text.Trim(), port);
        TxtServerDiagnostics.Text = res.Succeeded
            ? $"{res.Summary} ({res.LatencyMs}ms) • Cert: {res.CertificateSubject} [{res.CertificateThumbprint}]"
            : res.Summary;
    }

    private async void BtnSaveEndpoint_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(TxtServerPort.Text.Trim(), out int port))
        {
            TxtServerDiagnostics.Text = "Port must be numeric (1 - 65535).";
            return;
        }

        var host = TxtServerHost.Text.Trim();
        TxtServerDiagnostics.Text = "Verifying the new HTTPS endpoint before saving...";
        var result = await _recovery.UpdateServerEndpointVerifiedAsync(host, port);
        TxtServerDiagnostics.Text = result.Message;
        if (result.Succeeded)
            await _ipc.SendMessageAsync(new LockScreenIpcMessage { MessageType = "RECOVERY_RECONNECT", TimestampUtc = DateTime.UtcNow });
    }

    private async void BtnReconnectAgent_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await _ipc.SendMessageAsync(new LockScreenIpcMessage
        {
            MessageType = "RECOVERY_RECONNECT",
            TimestampUtc = DateTime.UtcNow
        });
        TxtServerDiagnostics.Text = ok
            ? "Reconnect signal delivered to Agent Service."
            : "Could not reach Agent IPC pipe.";
    }

    private void BtnImportCert_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Public X.509 Certificate (*.cer)|*.cer",
            Title = "Select Server Public Trust Certificate (.cer)"
        };
        if (dlg.ShowDialog(this) != true) return;

        var res = RecoveryCenterService.InstallPublicTrustCertificate(dlg.FileName, TxtCertificateSha256.Text, ChkCertificateAuthorized.IsChecked == true);
        TxtCertStatus.Text = res.Message;
    }

    private void BtnRestartService_Click(object sender, RoutedEventArgs e)
    {
        if (!RecoveryCenterService.IsElevatedAdministrator())
        {
            TxtCertStatus.Text = "Restarting Windows Services requires elevated Administrator privileges.";
            return;
        }

        try
        {
            using var stop = Process.Start(new ProcessStartInfo("sc.exe", "stop GamingCafeClientAgent") { UseShellExecute = false, CreateNoWindow = true });
            stop?.WaitForExit(8000);
            using var start = Process.Start(new ProcessStartInfo("sc.exe", "start GamingCafeClientAgent") { UseShellExecute = false, CreateNoWindow = true });
            start?.WaitForExit(8000);
            LoadSummaryUi();
            TxtCertStatus.Text = "Service restart issued cleanly.";
        }
        catch (Exception ex)
        {
            TxtCertStatus.Text = $"Service restart failed: {ex.Message}";
        }
    }

    private async void BtnEnterInstallMode_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await _ipc.SendMessageAsync(new LockScreenIpcMessage { MessageType = "INSTALL_MODE_START", TimestampUtc = DateTime.UtcNow });
        TxtInstallModeStatus.Text = ok
            ? "Game Installation Mode active. Install/patch games cleanly, then click 'Restore Kiosk Lock' when done."
            : "Maintenance lease required. Authenticate first or enter maintenance from Admin Dashboard.";
    }

    private void BtnScanGames_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Game Library Root Folder to Scan"
        };
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        var registered = _catalog.List().Select(g => _catalog.FindExecutable(g.GameId) ?? string.Empty)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _scannedGames.Clear();
        _scannedGames.AddRange(RecoveryCenterService.ScanForGameExecutables([dlg.FolderName], registered));
        DetectedGamesList.Items.Clear();
        foreach (var item in _scannedGames)
        {
            DetectedGamesList.Items.Add($"{item.Title} — {item.ExecutablePath}{(item.AlreadyRegistered ? " [Synced]" : "")}");
        }
        TxtInstallModeStatus.Text = $"Scanned '{dlg.FolderName}': detected {_scannedGames.Count} launchable game executable(s).";
    }

    private void BtnCopyGameJson_Click(object sender, RoutedEventArgs e)
    {
        int idx = DetectedGamesList.SelectedIndex;
        if (idx < 0 || idx >= _scannedGames.Count)
        {
            TxtInstallModeStatus.Text = "Select a detected game executable from the list first.";
            return;
        }
        var selected = _scannedGames[idx];
        var json = JsonSerializer.Serialize(new
        {
            title = selected.Title,
            executablePath = selected.ExecutablePath,
            workingDirectory = selected.WorkingDirectory
        }, new JsonSerializerOptions { WriteIndented = true });
        Clipboard.SetText(json);
        TxtInstallModeStatus.Text = $"Copied executable registration JSON for '{selected.Title}' to clipboard.";
    }

    private async void BtnExitInstallMode_Click(object sender, RoutedEventArgs e)
    {
        await _ipc.SendMessageAsync(new LockScreenIpcMessage { MessageType = "MAINTENANCE_RELOCK", TimestampUtc = DateTime.UtcNow });
        TxtInstallModeStatus.Text = "Kiosk protection relock command issued.";
        Close();
    }

    private void BtnResetEnrollment_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "Back up identity.bin + agent_config.json with SHA-256 verification and clear BackendDeviceId for authorized re-enrollment?",
            "Confirm Re-Enrollment Backup & Reset",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var result = _recovery.BackupAndResetEnrollment();
        TxtIdentityActionStatus.Text = result.BackupDirectory != null
            ? $"{result.Message} Backup: {result.BackupDirectory}"
            : result.Message;
        LoadSummaryUi();
    }

    private async void BtnClearUpdate_Click(object sender, RoutedEventArgs e)
    {
        var res = _recovery.ClearFailedUpdateState();
        await _ipc.SendMessageAsync(new LockScreenIpcMessage
        {
            MessageType = "UPDATE_STATUS",
            PayloadJson = "{\"isUpdating\":false}"
        });
        TxtIdentityActionStatus.Text = res.Message;
    }

    private void BtnExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "ZIP Archive (*.zip)|*.zip",
            FileName = $"gcms-diagnostics-{Environment.MachineName}-{DateTime.UtcNow:yyyyMMddHHmm}.zip",
            Title = "Export Sanitized Diagnostic Bundle"
        };
        if (dlg.ShowDialog(this) != true) return;

        var res = _recovery.ExportDiagnosticBundle(dlg.FileName);
        TxtDiagStatus.Text = res.Message;
    }

    private void BtnExitCompanion_Click(object sender, RoutedEventArgs e)
    {
        if (!RecoveryCenterService.IsElevatedAdministrator()) return;
        if (MessageBox.Show("Exit interactive LockScreen Companion now?", "Confirm Exit",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            Close();
            _exitCompanionCallback();
        }
    }

    private async void BtnRelockAndClose_Click(object sender, RoutedEventArgs e)
    {
        await _ipc.SendMessageAsync(new LockScreenIpcMessage { MessageType = "MAINTENANCE_RELOCK", TimestampUtc = DateTime.UtcNow });
        Close();
    }

    private void BtnCloseOnly_Click(object sender, RoutedEventArgs e) => Close();
}

using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace GamingCafe.ServerCertificateManager;

internal static class Program
{
    [STAThread]
    public static void Main() => new Application().Run(new CertificateWindow());
}

internal sealed class CertificateWindow : Window
{
    private readonly TextBox _hostname = new() { Text = Environment.MachineName, MinWidth = 280 };
    private readonly ComboBox _addresses = new() { MinWidth = 280, DisplayMemberPath = nameof(LanAddress.Description) };
    private readonly TextBox _port = new() { Text = "5022" };
    private readonly TextBox _backend = new() { MinWidth = 280, Text = FindBackend() };
    private readonly TextBox _backendAccount = new() { MinWidth = 280, Text = $"{Environment.UserDomainName}\\{Environment.UserName}" };
    private readonly CheckBox _authorize = new() { Content = "I authorize certificate generation and local machine trust", Margin = new Thickness(0, 12, 0, 12) };
    private readonly TextBox _output = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 190 };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _lifecycleButtons = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _importThumbprint = new() { MinWidth = 280 };

    public CertificateWindow()
    {
        Title = "GCMS Server Certificate Manager";
        Width = 750; Height = 690; MinWidth = 650; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock { Text = "GCMS Server Certificate Manager", FontSize = 23, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkRed });
        body.Children.Add(new TextBlock { Text = "Select the LAN address and Backend folder. Existing approved certificates are reused. Address changes require a separately authorized rotation.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) });
        AddField(body, "Windows hostname", _hostname);
        AddField(body, "Network adapter and LAN IPv4 address", _addresses);
        AddField(body, "HTTPS port", _port);
        AddField(body, "Windows account that runs the Backend (granted read-only access to the private key)", _backendAccount);
        AddField(body, "Backend directory (source or published Server)", _backend);
        var browse = new Button { Content = "Choose Backend directory", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 5, 12, 5) };
        browse.Click += (_, _) => { var dialog = new OpenFolderDialog { Title = "Choose Backend directory" }; if (dialog.ShowDialog(this) == true) _backend.Text = dialog.FolderName; };
        body.Children.Add(browse);
        body.Children.Add(_authorize);
        AddButton("Generate and Configure", "Provision");
        AddButton("View status", "Inspect");
        AddButton("Verify connection", "Verify");
        AddButton("Build site Client installer", "BuildInstaller");
        body.Children.Add(_buttons);
        // Lifecycle of an existing approval (Invoke-GcmsCertificateLifecycle.ps1): a changed Wi-Fi/IP, renewal, an existing
        // enterprise certificate, public trust export and rollback, without running scripts by hand.
        body.Children.Add(new TextBlock { Text = "Existing certificate: change address, renew, import, export, roll back", Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold });
        AddLifecycleButton("Certificate details", "Details", needsAuthorization: false);
        AddLifecycleButton("Change endpoint (new IP/host/port)", "ChangeEndpoint", needsAuthorization: true);
        AddLifecycleButton("Renew certificate", "Renew", needsAuthorization: true);
        AddLifecycleButton("Export public trust (.cer/.pem)", "ExportPublic", needsAuthorization: false);
        AddLifecycleButton("Roll back last change", "Rollback", needsAuthorization: true);
        body.Children.Add(_lifecycleButtons);
        AddField(body, "Import: thumbprint of an existing certificate in LocalMachine\\My (optional)", _importThumbprint);
        var import = new Button { Content = "Import existing certificate", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 5, 12, 5) };
        import.Click += async (_, _) => await RunLifecycleAsync("Import", needsAuthorization: true);
        body.Children.Add(import);
        body.Children.Add(new TextBlock { Text = "Certificate and connection status", Margin = new Thickness(0, 14, 0, 5), FontWeight = FontWeights.SemiBold });
        body.Children.Add(_output);
        body.Children.Add(new TextBlock { Text = "The Backend must be running to verify HTTPS. Key access is checked for the current administrator; a different Backend account may require separate permissions.", Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        LoadAddresses();
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 7, 0, 3) });
        panel.Children.Add(control);
    }

    private void AddButton(string label, string action)
    {
        var button = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += async (_, _) => await RunActionAsync(action);
        _buttons.Children.Add(button);
    }

    private void AddLifecycleButton(string label, string action, bool needsAuthorization)
    {
        var button = new Button { Content = label, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 8, 6) };
        button.Click += async (_, _) => await RunLifecycleAsync(action, needsAuthorization);
        _lifecycleButtons.Children.Add(button);
    }

    private async Task RunLifecycleAsync(string action, bool needsAuthorization)
    {
        if (needsAuthorization && _authorize.IsChecked != true)
        { _output.Text = "Tick the administrator authorization box before changing the server certificate or endpoint."; return; }
        var script = Path.Combine(AppContext.BaseDirectory, "Scripts", "Invoke-GcmsCertificateLifecycle.ps1");
        if (!File.Exists(script)) { _output.Text = "The certificate lifecycle script is missing from the installation."; return; }
        var arguments = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Action", action };
        if (action is "ChangeEndpoint" or "Renew" or "Import" or "Rollback")
        {
            if (_addresses.SelectedItem is not LanAddress address || !int.TryParse(_port.Text, out var port) || port is < 1 or > 65535)
            { _output.Text = "Select a LAN address and enter a valid HTTPS port."; return; }
            arguments.AddRange(["-BackendDirectory", _backend.Text.Trim(), "-ServerHostname", _hostname.Text.Trim(), "-ServerIp", address.Address,
                "-Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "-BackendAccount", _backendAccount.Text.Trim(), "-AdministratorAuthorized"]);
            if (action == "Import")
            {
                if (_importThumbprint.Text.Trim().Length != 40) { _output.Text = "Enter the 40-character Windows thumbprint of the certificate to import."; return; }
                arguments.AddRange(["-CertificateThumbprint", _importThumbprint.Text.Trim()]);
            }
        }
        _buttons.IsEnabled = false; _lifecycleButtons.IsEnabled = false; _output.Text = "Working...";
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start certificate management.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            _output.Text = (await stdout) + (await stderr) + (process.ExitCode == 0 ? "" : $"\nOperation failed (exit code {process.ExitCode}). Nothing was left half-changed: the previous binding is restored on failure.");
            CertificateManagerLog.Write(action, process.ExitCode, _output.Text);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { _output.Text = $"Certificate management failed: {ex.Message}"; }
        finally { _buttons.IsEnabled = true; _lifecycleButtons.IsEnabled = true; }
    }

    private void LoadAddresses()
    {
        try
        {
            // Virtual switches (Hyper-V/WSL vEthernet, VMware, VirtualBox, VPN TAP) are excluded: gaming PCs cannot reach them.
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
                         n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) && !IsVirtualAdapter(n))
                         .OrderBy(n => n.GetIPProperties().GatewayAddresses.Count > 0 ? 0 : 1))
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal)))
                    _addresses.Items.Add(new LanAddress($"{(nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet")}: {nic.Name} — {unicast.Address}", unicast.Address.ToString()));
            if (_addresses.Items.Count > 0) _addresses.SelectedIndex = 0;
            else _output.Text = "No active LAN IPv4 address was detected.";
        }
        catch (NetworkInformationException ex) { _output.Text = $"Could not enumerate network adapters: {ex.Message}"; }
    }

    private async Task RunActionAsync(string action)
    {
        if (_addresses.SelectedItem is not LanAddress address || !int.TryParse(_port.Text, out var port) || port is < 1 or > 65535)
        { _output.Text = "Select a LAN address and enter a valid HTTPS port."; return; }
        if (action == "Provision" && _authorize.IsChecked != true)
        { _output.Text = "Administrator authorization is required before changing certificate trust."; return; }
        if (action == "BuildInstaller") { await BuildSiteInstallerAsync(); return; }
        var script = Path.Combine(AppContext.BaseDirectory, "Scripts", "Invoke-GcmsServerCertificateManager.ps1");
        if (!File.Exists(script)) { _output.Text = "The certificate management scripts are missing from the installation."; return; }
        _buttons.IsEnabled = false; _output.Text = "Working...";
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", script,
                         "-Action", action, "-ServerHostname", _hostname.Text.Trim(), "-ServerIp", address.Address,
                         "-Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "-BackendDirectory", _backend.Text.Trim() })
                start.ArgumentList.Add(arg);
            if (action == "Provision")
            {
                start.ArgumentList.Add("-BackendAccount"); start.ArgumentList.Add(_backendAccount.Text.Trim());
                start.ArgumentList.Add("-AdministratorAuthorized");
            }
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start certificate management.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            _output.Text = (await stdout) + (await stderr) + (process.ExitCode == 0 ? "" : $"\nOperation failed (exit code {process.ExitCode}).");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { _output.Text = $"Certificate management failed: {ex.Message}"; }
        finally { _buttons.IsEnabled = true; }
    }

    // The site installer embeds this server's approved public certificate and its recorded fingerprint, so every gaming PC at
    // the café can use the same installer. It needs the source checkout and build tools; a published Server folder cannot build it.
    private async Task BuildSiteInstallerAsync()
    {
        var script = FindBuildScript();
        if (script is null)
        { _output.Text = "The release build script was not found. Build the site installer from the source checkout: Build-ProductionRelease.ps1 -UseApprovedServerBinding."; return; }
        _buttons.IsEnabled = false; _output.Text = "Building the site Client installer. This takes several minutes...";
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                         "-UseApprovedServerBinding", "-ReleaseLabel", "site-" + DateTime.Now.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture) })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the release build.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var text = (await stdout) + (await stderr);
            _output.Text = (text.Length > 3000 ? text[^3000..] : text) + (process.ExitCode == 0 ? "\nSite installer built. Find Client\\GamingCafe.ClientSetup.exe in the new Release folder." : $"\nBuild failed (exit code {process.ExitCode}).");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { _output.Text = $"Site installer build failed: {ex.Message}"; }
        finally { _buttons.IsEnabled = true; }
    }

    private static string? FindBuildScript()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Scripts", "Deployment", "Scripts", "Build-ProductionRelease.ps1");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string FindBackend()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GamingCafe.Api.exe"))) return dir.FullName;
            var source = Path.Combine(dir.FullName, "Backend");
            if (File.Exists(Path.Combine(source, "GamingCafe.Api.csproj"))) return source;
        }
        return string.Empty;
    }

    internal static bool IsVirtualAdapter(NetworkInterface nic) =>
        new[] { "Hyper-V", "vEthernet", "VMware", "VirtualBox", "WSL", "TAP-", "Npcap", "Bluetooth", "Virtual" }
            .Any(marker => nic.Description.Contains(marker, StringComparison.OrdinalIgnoreCase) || nic.Name.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private sealed record LanAddress(string Description, string Address);
}

/// <summary>Persistent Certificate Manager log (no private keys or passwords are ever printed by the scripts).</summary>
internal static class CertificateManagerLog
{
    public static void Write(string action, int exitCode, string text)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "Certs", "logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, $"certificate-manager-{DateTime.Now:yyyyMM}.log"),
                $"[{DateTime.UtcNow:o}] {action} exit {exitCode}{Environment.NewLine}{text}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

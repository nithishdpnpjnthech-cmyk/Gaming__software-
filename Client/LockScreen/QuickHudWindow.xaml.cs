using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen;

/// <summary>
/// The floating timer shown while a player games: compact (timer and + TIME), expanded (player, end time, Player Hub) or
/// minimized (a small badge with the minutes left). It never takes focus from the game; the player may drag it, and it returns to
/// the Admin's corner for the next session. Opacity, corner and shortcut come from the Admin's timer settings.
/// </summary>
public partial class QuickHudWindow : Window
{
    public enum HudMode { Compact, Expanded, Minimized }

    public event EventHandler? DashboardRequested;
    public event EventHandler? ExtensionRequested;

    private static readonly Brush Lime = Frozen(Color.FromRgb(0xB7, 0xF5, 0x2A));
    private static readonly Brush Critical = Frozen(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush Online = Frozen(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush Offline = Frozen(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private string _corner = "TopRight";
    private (double Left, double Top)? _dragged;
    private Guid _sessionId;
    private bool _startExpanded;

    public HudMode Mode { get; private set; } = HudMode.Compact;

    public QuickHudWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(PreventMouseActivation);
        };
        SizeChanged += (_, _) => Place();
    }

    private static IntPtr PreventMouseActivation(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseActivate = 0x0021;
        const int MaNoActivate = 3;
        if (message != WmMouseActivate) return IntPtr.Zero;
        handled = true;
        return new IntPtr(MaNoActivate);
    }

    public void ApplySettings(TimerSettingsDto settings)
    {
        Opacity = settings.HudOpacity;
        _corner = settings.HudPosition;
        _startExpanded = settings.HudStartExpanded;
        TxtShortcutHint.Text = $"{settings.HudShortcut} shows or hides this timer.";
        Place();
    }

    /// <summary>A new session starts at the Admin's corner and default size.</summary>
    public void BeginSession(Guid sessionId)
    {
        if (sessionId == _sessionId) return;
        _sessionId = sessionId;
        _dragged = null;
        SetMode(_startExpanded ? HudMode.Expanded : HudMode.Compact);
    }

    public void UpdateHud(string station, string customerName, string timerText, int remainingSeconds, bool ipcConnected, DateTime? endsAtLocal = null)
    {
        TxtHeader.Text = station;
        TxtPlayer.Text = customerName;
        TxtTimer.Text = timerText;
        TxtTimer.Foreground = remainingSeconds <= 300 ? Critical : Lime;
        TxtMinimizedMinutes.Text = Math.Max(0, (int)Math.Ceiling(remainingSeconds / 60.0)).ToString();
        TxtEndsAt.Text = endsAtLocal is { } end ? $"Ends at {end:h:mm tt}" : string.Empty;
        StatusDot.Fill = ipcConnected ? Online : Offline;
    }

    public void SetMode(HudMode mode)
    {
        Mode = mode;
        MinimizedPanel.Visibility = mode == HudMode.Minimized ? Visibility.Visible : Visibility.Collapsed;
        RootPanel.Visibility = mode == HudMode.Minimized ? Visibility.Collapsed : Visibility.Visible;
        ExpandedPanel.Visibility = mode == HudMode.Expanded ? Visibility.Visible : Visibility.Collapsed;
        BtnAddTimeCompact.Visibility = mode == HudMode.Expanded ? Visibility.Collapsed : Visibility.Visible;
        BtnExpand.Content = mode == HudMode.Expanded ? "⌃" : "⌄";
        UpdateLayout();
        Place();
    }

    private void Place()
    {
        if (ActualWidth <= 0) return;
        var work = SystemParameters.WorkArea;
        var (left, top) = HudPlacement.Resolve(_corner, (work.Left, work.Top, work.Right, work.Bottom), ActualWidth, ActualHeight, _dragged);
        Left = left;
        Top = top;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindButton(source) != null) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        _dragged = (Left, Top);
    }

    private static Button? FindButton(DependencyObject? node)
    {
        while (node != null && node is not Button) node = VisualTreeHelper.GetParent(node);
        return node as Button;
    }

    private void Minimized_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => SetMode(HudMode.Compact);
    private void Minimize_Click(object sender, RoutedEventArgs e) => SetMode(HudMode.Minimized);
    private void ToggleExpanded_Click(object sender, RoutedEventArgs e) => SetMode(Mode == HudMode.Expanded ? HudMode.Compact : HudMode.Expanded);
    private void OpenDashboard_Click(object sender, RoutedEventArgs e) => DashboardRequested?.Invoke(this, EventArgs.Empty);
    private void RequestExtension_Click(object sender, RoutedEventArgs e) => ExtensionRequested?.Invoke(this, EventArgs.Empty);
}

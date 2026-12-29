using System.Windows.Forms;
using System.Windows;
using System.Windows.Threading;

namespace PCCompanion;

sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _tray;
    private readonly PopupWindow _popup;
    private bool _suppressShow;
    private DiagnosticsWindow? _diag;
    private readonly Watch.WatchRemote _watch;
    private WatchWindow? _watchWindow;
    private UpdateService.UpdateInfo? _pendingUpdate;   // set when a check finds one
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(3) };
    private bool _checkingForUpdates;
    private bool _manualCheckPending;
    private bool _disposed;

    public TrayManager(PopupWindow popup)
    {
        _popup = popup;
        _watch = new Watch.WatchRemote(popup, () =>
            _popup.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed) _popup.OnDefaultOutputChanged();
            })));
        _popup.IsVisibleChanged += OnPopupVisibilityChanged;
        _updateTimer.Tick += (_, _) => CheckForUpdates(interactive: false);

        _tray = new NotifyIcon
        {
            Text    = "PC Companion by Ski-24",
            Visible = true,
            Icon    = LoadIcon(),
        };
        _tray.MouseClick += OnTrayClick;
        _tray.BalloonTipClicked += OnUpdateBalloonClicked;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open PC Companion",   null, (_, _) => OpenPopup());
        menu.Items.Add("Apple Watch…",        null, (_, _) => OpenWatch());
        menu.Items.Add("Diagnostics / About", null, (_, _) => OpenDiagnostics());
        menu.Items.Add("Check for Updates…",  null, (_, _) => CheckForUpdates(interactive: true));
        menu.Items.Add("Copy GitHub link",    null, (_, _) => CopyProjectLink());
        menu.Items.Add("Open Logs Folder",    null, (_, _) => OpenLogsFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit",                null, (_, _) => System.Windows.Application.Current.Shutdown());
        _tray.ContextMenuStrip = menu;
    }

    // The first popup or the delayed startup check starts the timer. Reopening
    // the panel leaves the schedule intact, even while the tray is hidden.
    public void CheckForUpdatesIfDue()
    {
        if (_disposed || _updateTimer.IsEnabled) return;
        _updateTimer.Start();
        CheckForUpdates(interactive: false);
    }

    // interactive (menu) → always report the outcome and prompt immediately.
    // Automatic checks announce each version once.
    private async void CheckForUpdates(bool interactive)
    {
        if (_disposed || UpdateService.IsInstalling) return;
        // A manual check can join an automatic request already in progress.
        if (interactive) _manualCheckPending = true;
        if (_checkingForUpdates) return;
        _checkingForUpdates = true;
        UpdateService.CheckResult result;
        try { result = await UpdateService.CheckAsync(); }
        catch (Exception ex) { result = new(UpdateService.Status.Failed, null, ex.Message); }
        finally
        {
            _checkingForUpdates = false;
            interactive = _manualCheckPending;
            _manualCheckPending = false;
        }
        if (_disposed || UpdateService.IsInstalling) return;

        switch (result.Status)
        {
            case UpdateService.Status.UpdateAvailable:
                if (interactive)
                {
                    await UpdateService.ConfirmDownloadInstallAsync(result.Info!, null,
                        s => _tray.Text = "PC Companion — " + s);
                }
                else if (result.Info!.Version != _pendingUpdate?.Version)
                {
                    _pendingUpdate = result.Info;
                    _popup.ShowUpdateAvailable(result.Info);
                    _tray.BalloonTipTitle = "PC Companion update available";
                    _tray.BalloonTipText  = $"Version {result.Info.Tag} is ready. Click to install.";
                    _tray.ShowBalloonTip(8000);
                }
                break;

            case UpdateService.Status.UpToDate:
                if (interactive)
                    System.Windows.MessageBox.Show(
                        $"You're on the latest version (v{UpdateService.CurrentVersion}).",
                        "PC Companion", System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Information);
                break;

            default:
                if (interactive)
                    System.Windows.MessageBox.Show(
                        "Couldn't check for updates.\n\n" + (result.Error ?? "Unknown error"),
                        "PC Companion", System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Warning);
                break;
        }
    }

    private async void OnUpdateBalloonClicked(object? sender, EventArgs e)
    {
        if (_pendingUpdate is null) return;
        var info = _pendingUpdate;
        await UpdateService.ConfirmDownloadInstallAsync(info, null,
            s => _tray.Text = "PC Companion — " + s);
    }

    // Right-click menu actions (run on the UI thread — NotifyIcon events fire there).
    private void OpenPopup()
    {
        if (_popup.IsVisible) _popup.Activate();
        else                  _popup.ShowPopup();
    }

    private void OpenWatch()
    {
        if (_watchWindow is not null) { _watchWindow.Activate(); return; }
        _watchWindow = new WatchWindow(_watch);
        _watchWindow.Closed += (_, _) => _watchWindow = null;
        _watchWindow.Show();
    }

    private void OpenDiagnostics()
    {
        if (_diag is not null) { _diag.Activate(); return; }
        _diag = new DiagnosticsWindow();
        _diag.Closed += (_, _) => _diag = null;
        _diag.Show();
        _diag.Activate();
    }

    private static void CopyProjectLink()
    {
        try { System.Windows.Forms.Clipboard.SetText(UpdateService.ProjectUrl); }
        catch (Exception ex)
        {
            Logger.Log($"CopyProjectLink: {ex.Message}");
            MessageBox.Show("Couldn't copy the link. Find PC Companion at\n" + UpdateService.ProjectUrl,
                "PC Companion", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static void OpenLogsFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.Logs);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppPaths.Logs,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Logger.Log($"OpenLogsFolder: {ex.Message}"); }
    }

    private void OnTrayClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_suppressShow) return;

        if (_popup.IsVisible)
            _popup.HidePopup();
        else
            _popup.ShowPopup();
    }

    private void OnPopupVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_popup.IsVisible)
        {
            CheckForUpdatesIfDue();
            return;
        }
        _suppressShow = true;
        Task.Delay(300).ContinueWith(_ => _suppressShow = false);
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                                     .GetManifestResourceStream("pccontrol.ico");
            if (stream is not null) return new System.Drawing.Icon(stream);
        }
        catch { }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _disposed = true;
        _updateTimer.Stop();
        _popup.IsVisibleChanged -= OnPopupVisibilityChanged;
        _watchWindow?.Close();
        _watch.Dispose();
        _tray.Dispose();
    }
}

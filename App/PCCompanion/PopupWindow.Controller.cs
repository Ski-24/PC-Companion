namespace PCCompanion;

public partial class PopupWindow
{
    private readonly DualSenseControls _dualSense;
    private bool _gopherControlsRunning;
    private bool _dualSenseStartFailed;

    internal void ShutdownDualSense() => _dualSense.Dispose();

    private bool ControllerControlsEnabled { get; set; }

    private void InitializeControllerControls()
    {
        var settings = AppSettings.Current;
        bool enabled = settings.ControllerControlsEnabled ??
            (settings.DualSenseDesktopEnabled || settings.DualSenseTouchpadEnabled || GopherManager.IsRunning);
        SetControllerControls(enabled);
    }

    private void SetControllerControls(bool enabled)
    {
        ControllerControlsEnabled = enabled;
        try
        {
            GopherManager.EnsureRunning(enabled);
        }
        catch (Exception ex)
        {
            Logger.Log($"Controller: couldn't change Gopher360 state: {ex.Message}");
        }
        _gopherControlsRunning = GopherManager.IsRunning;
        _dualSenseStartFailed = !_dualSense.SetEnabled(enabled, enabled);

        var settings = AppSettings.Current;
        if (settings.ControllerControlsEnabled != enabled ||
            settings.DualSenseDesktopEnabled || settings.DualSenseTouchpadEnabled)
        {
            settings.ControllerControlsEnabled = enabled;
            settings.DualSenseDesktopEnabled = false;
            settings.DualSenseTouchpadEnabled = false;
            settings.Save();
        }
        UpdateControllerCard();
    }

    private void UpdateControllerCard()
    {
        bool enabled = ControllerControlsEnabled;
        GopherBtn.Text = enabled ? "Turn Off" : "Turn On";
        GopherStatus.Text = enabled ? "ON" : "OFF";
        GopherStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            enabled ? "GoodBrush" : "BadBrush");

        string? detail;
        if (_gopherControlsRunning != enabled)
            detail = enabled ? "Gopher360 unavailable" : "Gopher360 still running";
        else if (_dualSenseStartFailed)
            detail = "DualSense unavailable";
        else if (enabled && _dualSense.IsConnected)
            detail = _dualSense.IsTouchAvailable ? "Touchpad ready" : "Waiting for touch data";
        else
            detail = null;

        ControllerDetail.Text = detail is null ? "" : $" · {detail}";
        ControllerDetail.ToolTip = detail == "Waiting for touch data"
            ? "Try reconnecting the DualSense or using a USB data cable." : detail;
    }
}

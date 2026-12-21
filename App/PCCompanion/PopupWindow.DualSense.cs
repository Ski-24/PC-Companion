using System.Windows;

namespace PCCompanion;

public partial class PopupWindow
{
    private readonly DualSenseControls _dualSense;
    private bool _dualSenseStartFailed;

    internal void ShutdownDualSense() => _dualSense.Dispose();

    private void OnDualSenseClick(object sender, RoutedEventArgs e)
        => SetDualSenseControls(!_dualSense.DesktopEnabled, _dualSense.TouchpadEnabled);

    private void OnDualSenseTouchpadClick(object sender, RoutedEventArgs e)
        => SetDualSenseControls(_dualSense.DesktopEnabled, !_dualSense.TouchpadEnabled);

    private void SetDualSenseControls(bool desktop, bool touchpad)
    {
        if (_editMode) return;
        _dualSenseStartFailed = !_dualSense.SetEnabled(desktop, touchpad);
        if (!_dualSenseStartFailed)
        {
            var settings = AppSettings.Current;
            settings.DualSenseDesktopEnabled = desktop;
            settings.DualSenseTouchpadEnabled = touchpad;
            settings.Save();
        }
        UpdateDualSenseCard();
    }

    private void UpdateDualSenseCard()
    {
        DualSenseButton.Content = _dualSense.DesktopEnabled ? "Turn Off" : "Turn On";
        DualSenseTouchpadButton.Content = _dualSense.TouchpadEnabled ? "Turn Off" : "Turn On";
        DualSenseStatus.Text = _dualSense.DesktopEnabled
            ? _dualSense.IsDesktopAvailable ? "Desktop controls ready" :
                _dualSense.IsConnected ? "Waiting for controller input" : "Connect controller"
            : "Desktop controls off";
        DualSenseStatus.ToolTip = _dualSense.DesktopEnabled && _dualSense.IsConnected &&
            !_dualSense.IsDesktopAvailable ? "Release the sticks and buttons, then try a D-pad direction." : null;
        DualSenseTouchpadStatus.Text = _dualSense.TouchpadEnabled
            ? _dualSense.IsTouchAvailable ? "Touchpad ready" :
                _dualSense.IsConnected ? "Touch data unavailable" : "Touchpad · Connect controller"
            : "Touchpad off";
        DualSenseTouchpadStatus.ToolTip = _dualSense.TouchpadEnabled && _dualSense.IsConnected &&
            !_dualSense.IsTouchAvailable ? "Keep DualSense Client open for Bluetooth touch data, or connect by USB." : null;
        if (_dualSenseStartFailed) DualSenseStatus.Text = "Controller input unavailable";
        DualSenseStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _dualSense.DesktopEnabled && _dualSense.IsDesktopAvailable ? "GoodBrush" : "TextBrush");
        DualSenseTouchpadStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _dualSense.TouchpadEnabled && _dualSense.IsTouchAvailable ? "GoodBrush" : "TextBrush");
    }
}

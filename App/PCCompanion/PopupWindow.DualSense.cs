using System.Windows;

namespace PCCompanion;

public partial class PopupWindow
{
    private readonly DualSenseMediaControls _dualSense;
    private bool _dualSenseStartFailed;

    internal void ShutdownDualSense() => _dualSense.Dispose();

    private void OnDualSenseClick(object sender, RoutedEventArgs e)
        => SetDualSenseControls(!_dualSense.DpadEnabled, _dualSense.TouchpadEnabled);

    private void OnDualSenseTouchpadClick(object sender, RoutedEventArgs e)
        => SetDualSenseControls(_dualSense.DpadEnabled, !_dualSense.TouchpadEnabled);

    private void SetDualSenseControls(bool dpad, bool touchpad)
    {
        if (_editMode) return;
        _dualSenseStartFailed = !_dualSense.SetEnabled(dpad, touchpad);
        if (!_dualSenseStartFailed)
        {
            var settings = AppSettings.Current;
            settings.DualSenseDpadEnabled = dpad;
            settings.DualSenseTouchpadEnabled = touchpad;
            settings.Save();
        }
        UpdateDualSenseCard();
    }

    private void UpdateDualSenseCard()
    {
        DualSenseButton.Content = _dualSense.DpadEnabled ? "Turn Off" : "Turn On";
        DualSenseTouchpadButton.Content = _dualSense.TouchpadEnabled ? "Turn Off" : "Turn On";
        DualSenseStatus.Text = _dualSense.DpadEnabled
            ? _dualSense.IsConnected ? "D-pad ready" : "D-pad · Connect controller"
            : "D-pad off";
        DualSenseTouchpadStatus.Text = _dualSense.TouchpadEnabled
            ? _dualSense.IsTouchAvailable ? "Touchpad ready" :
                _dualSense.IsConnected ? "Touch data unavailable" : "Touchpad · Connect controller"
            : "Touchpad off";
        DualSenseTouchpadStatus.ToolTip = _dualSense.TouchpadEnabled && _dualSense.IsConnected &&
            !_dualSense.IsTouchAvailable ? "Keep DualSense Client open for Bluetooth touch data, or connect by USB." : null;
        if (_dualSenseStartFailed) DualSenseStatus.Text = "Controller input unavailable";
        DualSenseStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _dualSense.DpadEnabled && _dualSense.IsConnected ? "GoodBrush" : "TextBrush");
        DualSenseTouchpadStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _dualSense.TouchpadEnabled && _dualSense.IsTouchAvailable ? "GoodBrush" : "TextBrush");
    }
}

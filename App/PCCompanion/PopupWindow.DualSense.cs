using System.Windows;

namespace PCCompanion;

public partial class PopupWindow
{
    private readonly DualSenseMediaControls _dualSense;
    private bool _dualSenseStartFailed;

    internal void ShutdownDualSense() => _dualSense.Dispose();

    private void OnDualSenseClick(object sender, RoutedEventArgs e)
    {
        if (_editMode) return;
        bool enable = !_dualSense.IsEnabled;
        _dualSenseStartFailed = !_dualSense.SetEnabled(enable);
        if (!_dualSenseStartFailed)
        {
            var settings = AppSettings.Current;
            settings.DualSenseDpadEnabled = enable;
            settings.Save();
        }
        UpdateDualSenseCard();
    }

    private void UpdateDualSenseCard()
    {
        DualSenseButton.Content = _dualSense.IsEnabled ? "Turn Off" : "Turn On";
        DualSenseStatus.Text = _dualSense.IsEnabled
            ? _dualSense.IsConnected ? "D-pad ready" : "Connect controller"
            : _dualSenseStartFailed ? "D-pad unavailable" : "Off";
        DualSenseStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _dualSense.IsConnected ? "GoodBrush" : "TextBrush");
    }
}

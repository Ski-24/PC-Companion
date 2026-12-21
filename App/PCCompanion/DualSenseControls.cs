namespace PCCompanion;

internal sealed class DualSenseControls(Action onConnectionChanged) : IDisposable
{
    private readonly DualSenseGopherControls _desktop = new();
    private readonly DualSenseTouchpad _touchpad = new();
    private DualSenseInput? _input;

    public bool DesktopEnabled { get; private set; }
    public bool TouchpadEnabled { get; private set; }
    public bool IsConnected => _input?.IsConnected == true;
    public bool IsDesktopAvailable => _input?.IsGamepadAvailable == true;
    public bool IsTouchAvailable => _input?.IsTouchpadAvailable == true;

    public bool SetEnabled(bool desktop, bool touchpad)
    {
        if (!desktop && !touchpad)
        {
            Dispose();
            return true;
        }

        try
        {
            _input ??= new DualSenseInput(_desktop.Update, onConnectionChanged, _touchpad.Update);
            DesktopEnabled = desktop;
            TouchpadEnabled = touchpad;
            _input.SetGamepadEnabled(desktop);
            _input.SetTouchpadEnabled(touchpad);
            if (!desktop) _desktop.Reset();
            if (!touchpad) _touchpad.Reset();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log($"DualSense: couldn't configure input: {ex.Message}");
            Dispose();
            return false;
        }
    }

    public void Dispose()
    {
        _desktop.Reset();
        _touchpad.Reset();
        var input = _input;
        _input = null;
        DesktopEnabled = TouchpadEnabled = false;
        input?.Dispose();
    }
}

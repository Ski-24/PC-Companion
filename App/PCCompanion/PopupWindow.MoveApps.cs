using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace PCCompanion;

public partial class PopupWindow
{
    private DispatcherTimer _nextAppTimer = null!;
    private MoveAppsSnapshot _moveApps = new(null, []);
    private int _moveAppIndex;
    private bool _movingApp;
    private bool _nextClickFromMouse;

    private MovableApp? SelectedMoveApp => _moveApps.Apps.Count == 0 ? null : _moveApps.Apps[_moveAppIndex];

    private void InitializeMoveAppsCard()
    {
        _nextAppTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime),
        };
        _nextAppTimer.Tick += (_, _) =>
        {
            _nextAppTimer.Stop();
            SelectNextMoveApp();
        };
        UpdateMoveAppsControls();
    }

    private void RefreshMoveAppsWhenVisible()
    {
        if (_movingApp || !AppSettings.Current.Cards.Any(card => card.Id == "MoveApps" && card.Visible))
            return;

        _nextAppTimer.Stop();
        RefreshMoveApps(SelectedMoveApp?.Executable);
    }

    private void RefreshMoveApps(string? preferredExecutable, bool cycle = false, string? feedback = null)
    {
        _moveApps = AppWindowMover.GetSnapshot();
        int count = _moveApps.Apps.Count;
        int preferredIndex = _moveApps.Apps.FindIndex(app =>
            string.Equals(app.Executable, preferredExecutable, StringComparison.OrdinalIgnoreCase));
        if (count == 0)
            _moveAppIndex = 0;
        else if (preferredIndex >= 0)
            _moveAppIndex = (preferredIndex + (cycle ? 1 : 0)) % count;
        else
            _moveAppIndex %= count;

        UpdateMoveAppsControls(feedback);
    }

    private static string WindowCount(int count) => count == 1 ? "1 window" : $"{count} windows";

    private void UpdateMoveAppsControls(string? feedback = null)
    {
        var selected = SelectedMoveApp;
        var destination = _moveApps.Destination;
        MoveAppsSelection.Text = selected?.Name ?? "No apps to move";
        MoveAppsSelection.ToolTip = selected is null ? null : $"{selected.Name} ({Path.GetFileName(selected.Executable)})";
        MoveAppsDestination.Text = destination is null ? "Connect a second display in Extend mode" :
            $"To {destination.Label}" + (selected is null ? "" : $"  •  {WindowCount(selected.WindowCount)}");
        MoveAppsDestination.ToolTip = MoveAppsDestination.Text;
        MoveAppsFeedback.Text = feedback ?? (selected is null ? "" : "Click Next to browse · Double-click to move");
        MoveAppsFeedback.ToolTip = MoveAppsFeedback.Text;
        bool ready = !_editMode && !_movingApp;
        NextAppButton.IsEnabled = ready && destination is not null;
        MoveAppButton.IsEnabled = ready && selected is not null;
    }

    private async void OnNextAppMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_nextAppTimer.IsEnabled) return;
        _nextAppTimer.Stop();
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            await MoveSelectedAppAsync();
            return;
        }
        SelectNextMoveApp();
    }

    private void OnNextAppClick(object sender, RoutedEventArgs e)
    {
        if (_nextClickFromMouse)
        {
            _nextClickFromMouse = false;
            _nextAppTimer.Start();
        }
        else
            SelectNextMoveApp();
    }

    private void OnNextAppMouseUp(object sender, MouseButtonEventArgs e)
    {
        _nextClickFromMouse = NextAppButton.IsPressed && NextAppButton.IsMouseOver;
    }

    private void SelectNextMoveApp()
    {
        if (!_editMode && !_movingApp && IsVisible)
            RefreshMoveApps(SelectedMoveApp?.Executable, cycle: true);
    }

    private async void OnMoveAppClick(object sender, RoutedEventArgs e)
    {
        _nextAppTimer.Stop();
        await MoveSelectedAppAsync();
    }

    private async Task MoveSelectedAppAsync()
    {
        if (_editMode || _movingApp || !IsVisible ||
            SelectedMoveApp is not { } app || _moveApps.Destination is not { } destination) return;

        _movingApp = true;
        UpdateMoveAppsControls($"Moving {app.Name}…");
        string? next = app.Executable;
        string feedback;
        try
        {
            var result = await AppWindowMover.MoveAsync(app.Executable, destination);
            if (result.DestinationMissing)
                feedback = "Display changed. Check the destination and try again.";
            else if (result.Requested == 0)
                feedback = $"{app.Name} has no windows left to move.";
            else if (result.Moved == result.Requested)
            {
                int nextIndex = (_moveAppIndex + 1) % _moveApps.Apps.Count;
                next = _moveApps.Apps[nextIndex].Executable;
                feedback = $"Moved {WindowCount(result.Moved)} for {app.Name}";
            }
            else
                feedback = $"Moved {result.Moved} of {WindowCount(result.Requested)} for {app.Name}";
        }
        catch (Exception ex)
        {
            Logger.Log($"Move Apps: {ex.Message}");
            feedback = $"Couldn't move {app.Name}.";
        }
        finally { _movingApp = false; }

        RefreshMoveApps(next, feedback: feedback);
    }
}

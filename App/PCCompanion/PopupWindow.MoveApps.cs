using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace PCCompanion;

public partial class PopupWindow
{
    internal const string MoveAppsKeyPrefix = "move-apps:";
    internal const string BringAppsBackKeyPrefix = "bring-apps-back:";
    internal sealed record MoveAppsKeyState(string? App, string? Selection, bool HasDestination, bool Moved);

    private sealed class AppSelection(bool bringBack)
    {
        public bool BringBack { get; } = bringBack;
        public MoveAppsSnapshot Snapshot { get; private set; } = new(null, null, []);
        public MovableApp? App => Snapshot.Apps.Count == 0 ? null : Snapshot.Apps[_index];
        public string Token { get; private set; } = "";
        public string? NextExecutable => Snapshot.Apps[(_index + 1) % Snapshot.Apps.Count].Executable;
        private int _index;

        public void Refresh(string? preferredExecutable, bool cycle)
        {
            var previous = App;
            var oldSnapshot = Snapshot;
            Snapshot = AppWindowMover.GetSnapshot(BringBack);
            int count = Snapshot.Apps.Count;
            int preferredIndex = Snapshot.Apps.FindIndex(app =>
                string.Equals(app.Executable, preferredExecutable, StringComparison.OrdinalIgnoreCase));
            if (count == 0)
                _index = 0;
            else if (preferredIndex >= 0)
                _index = (preferredIndex + (cycle ? 1 : 0)) % count;
            else
                _index %= count;

            if (!string.Equals(previous?.Executable, App?.Executable, StringComparison.OrdinalIgnoreCase) ||
                !AppWindowMover.SameMonitor(oldSnapshot.Source, Snapshot.Source) ||
                !AppWindowMover.SameMonitor(oldSnapshot.Destination, Snapshot.Destination))
                Token = Guid.NewGuid().ToString("N");
        }
    }

    private DispatcherTimer _nextAppTimer = null!;
    private readonly AppSelection _moveApps = new(false);
    private readonly AppSelection _bringAppsBack = new(true);
    private bool _movingApp;
    private bool _nextClickFromMouse;
    private string? _moveAppsFeedback;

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
        _moveApps.Refresh(_moveApps.App?.Executable, cycle: false);
        _bringAppsBack.Refresh(_bringAppsBack.App?.Executable, cycle: false);
        _moveAppsFeedback = null;
        UpdateMoveAppsControls();
    }

    private void SelectNextApp(AppSelection selection)
    {
        selection.Refresh(selection.App?.Executable, cycle: true);
        _moveAppsFeedback = null;
        UpdateMoveAppsControls();
    }

    private static string WindowCount(int count) => count == 1 ? "1 window" : $"{count} windows";

    private void UpdateMoveAppsControls()
    {
        UpdateAppRow(_moveApps, MoveAppsSelection, MoveAppsDestination, NextAppButton, MoveAppButton);
        UpdateAppRow(_bringAppsBack, BringAppsBackSelection, BringAppsBackDestination,
            NextBringBackAppButton, BringBackAppButton);
        MoveAppsFeedback.Text = _moveAppsFeedback ??
            (_moveApps.Snapshot.Destination is null ? "Connect a second display in Extend mode" : "");
        MoveAppsFeedback.ToolTip = MoveAppsFeedback.Text;
    }

    private void UpdateAppRow(AppSelection selection, System.Windows.Controls.TextBlock appText,
        System.Windows.Controls.TextBlock destinationText, System.Windows.Controls.Button next,
        System.Windows.Controls.Button move)
    {
        var app = selection.App;
        var destination = selection.Snapshot.Destination;
        appText.Text = app?.Name ?? (selection.BringBack ? "No apps to bring back" : "No apps to move");
        appText.ToolTip = app is null ? null : $"{app.Name} ({Path.GetFileName(app.Executable)})";
        destinationText.Text = destination is null ? "" :
            (selection.BringBack ? "To primary" : $"To {destination.Label}") +
            (app is null ? "" : $"  •  {WindowCount(app.WindowCount)}");
        destinationText.ToolTip = destination is null ? null :
            selection.BringBack ? "To " + destination.Label : destinationText.Text;
        bool ready = !_editMode && !_movingApp;
        next.IsEnabled = ready && destination is not null;
        move.IsEnabled = ready && app is not null;
    }

    private async void OnNextAppMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_nextAppTimer.IsEnabled) return;
        _nextAppTimer.Stop();
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            await MoveSelectedAppAsync(_moveApps);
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
            SelectNextApp(_moveApps);
    }

    private async void OnMoveAppClick(object sender, RoutedEventArgs e)
    {
        _nextAppTimer.Stop();
        await MoveSelectedAppAsync(_moveApps);
    }

    private void OnNextBringBackAppClick(object sender, RoutedEventArgs e)
    {
        if (!_editMode && !_movingApp && IsVisible)
            SelectNextApp(_bringAppsBack);
    }

    private async void OnBringBackAppClick(object sender, RoutedEventArgs e)
    {
        _nextAppTimer.Stop();
        await MoveSelectedAppAsync(_bringAppsBack);
    }

    internal async Task<MoveAppsKeyState> HandleMoveAppsKeyCommand(string command, bool bringBack)
    {
        var selection = bringBack ? _bringAppsBack : _moveApps;
        bool moved = false;
        if (!_movingApp && !_editMode)
        {
            string action = command[(bringBack ? BringAppsBackKeyPrefix.Length : MoveAppsKeyPrefix.Length)..];
            if (action == "next")
            {
                if (!bringBack) _nextAppTimer.Stop();
                SelectNextApp(selection);
            }
            else if (action == "status")
            {
                if (bringBack || !_nextAppTimer.IsEnabled)
                {
                    selection.Refresh(selection.App?.Executable, cycle: false);
                    UpdateMoveAppsControls();
                }
            }
            else if (selection.App is not null && action == "move:" + selection.Token)
            {
                _nextAppTimer.Stop();
                moved = await MoveSelectedAppAsync(selection);
            }
        }

        return new(selection.App?.Name, selection.App is null ? null : selection.Token,
            selection.Snapshot.Destination is not null, moved);
    }

    private async Task<bool> MoveSelectedAppAsync(AppSelection selection)
    {
        if (_editMode || _movingApp ||
            selection.App is not { } app || selection.Snapshot.Destination is not { } destination) return false;

        _movingApp = true;
        _moveAppsFeedback = $"Moving {app.Name}…";
        UpdateMoveAppsControls();
        var other = selection.BringBack ? _moveApps : _bringAppsBack;
        string? next = app.Executable;
        string? otherApp = other.App?.Executable;
        bool success = false;
        try
        {
            var result = await AppWindowMover.MoveAsync(app.Executable, destination, selection.Snapshot.Source);
            if (result.DestinationMissing)
                _moveAppsFeedback = "Display changed. Check the destination and try again.";
            else if (result.Requested == 0)
                _moveAppsFeedback = $"{app.Name} has no windows left to move.";
            else if (result.Moved == result.Requested)
            {
                success = true;
                next = selection.NextExecutable;
                otherApp = app.Executable;
                _moveAppsFeedback = selection.BringBack
                    ? $"Brought back {WindowCount(result.Moved)} for {app.Name}"
                    : $"Moved {WindowCount(result.Moved)} for {app.Name}";
            }
            else
                _moveAppsFeedback = $"Moved {result.Moved} of {WindowCount(result.Requested)} for {app.Name}";
        }
        catch (Exception ex)
        {
            Logger.Log($"Move Apps: {ex.Message}");
            _moveAppsFeedback = $"Couldn't move {app.Name}.";
        }
        finally { _movingApp = false; }

        selection.Refresh(next, cycle: false);
        other.Refresh(otherApp, cycle: false);
        UpdateMoveAppsControls();
        return success;
    }
}

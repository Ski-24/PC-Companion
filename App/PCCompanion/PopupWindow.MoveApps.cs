using System.Windows;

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

    private readonly AppSelection _moveApps = new(false);
    private readonly AppSelection _bringAppsBack = new(true);
    private MoveAllSnapshot _batch = new(null, false, 0, 0);
    private bool _movingApp;
    private string? _moveAppsFeedback;

    private void RefreshMoveAppsWhenVisible()
    {
        if (_movingApp || !AppSettings.Current.Cards.Any(card => card.Id == "MoveApps" && card.Visible))
            return;

        _moveAppsFeedback = null;
        RefreshBatch();
    }

    private void RefreshBatch()
    {
        try { _batch = AppWindowMover.GetAllSnapshot(); }
        catch (Exception ex)
        {
            Logger.Log($"Move Apps scan: {ex.Message}");
            _batch = new(null, false, 0, 0);
            _moveAppsFeedback = "Couldn't check displays. Reopen to retry.";
        }
        UpdateMoveAppsControls();
    }

    private static string WindowCount(int count) => count == 1 ? "1 window" : $"{count} windows";

    private void UpdateMoveAppsControls()
    {
        var display = _batch.Destination;
        MoveAppButton.Content = _movingApp ? "Moving…" : _batch.BringBack ? "Bring Back" : "Move All";
        MoveAppButton.IsEnabled = !_editMode && !_movingApp && display is not null && _batch.WindowCount > 0;
        MoveAppsDestination.Text = display is null ? "No second display" :
            _batch.BringBack ? "To primary display" : $"To display {display.SourceName.Split("DISPLAY")[^1]}";
        MoveAppsDestination.ToolTip = display?.Label;
        MoveAppButton.ToolTip = _batch.BringBack
            ? "Return moved windows to their original positions"
            : "Move background windows and restore minimized ones";
        MoveAppsFeedback.Text = _moveAppsFeedback ?? (display is null
            ? "Connect a second display in Extend mode."
            : (_batch.WindowCount == 0 ? "No windows to move" : $"{WindowCount(_batch.WindowCount)} ready") +
              (_batch.ProtectedCount > 0 ? $"  ·  {_batch.ProtectedCount} protected" : ""));
        MoveAppsFeedback.ToolTip = MoveAppsFeedback.Text;
    }

    private async void OnMoveAppClick(object sender, RoutedEventArgs e)
    {
        await MoveBatchAsync();
    }

    private async Task<bool> MoveBatchAsync()
    {
        if (_editMode || _movingApp || _batch.Destination is null || _batch.WindowCount == 0) return false;
        _movingApp = true;
        _moveAppsFeedback = _batch.BringBack ? "Returning windows…" : "Moving windows…";
        UpdateMoveAppsControls();
        try
        {
            // The mover rechecks foreground, display identity and direction before touching any windows.
            var result = await AppWindowMover.MoveAllAsync(_batch);
            string verb = _batch.BringBack ? "Returned" : "Moved";
            _moveAppsFeedback = result switch
            {
                { DestinationMissing: true } => "The display or window list changed. Try again.",
                { Requested: 0 } => "No eligible windows left.",
                _ when result.Moved == result.Requested => $"{verb} {WindowCount(result.Moved)}" +
                    (_batch.ProtectedCount > 0 ? $"  ·  {_batch.ProtectedCount} protected" : ""),
                _ => $"{verb} {result.Moved} of {WindowCount(result.Requested)}."
            };
            return result.Moved > 0 && result.Moved == result.Requested;
        }
        catch (Exception ex)
        {
            Logger.Log($"Move All Apps: {ex.Message}");
            _moveAppsFeedback = "Couldn't move windows. Try again.";
            return false;
        }
        finally
        {
            _movingApp = false;
            RefreshBatch();
        }
    }

    internal async Task<MoveAppsKeyState> HandleMoveAppsKeyCommand(string command, bool bringBack)
    {
        string action = command[(bringBack ? BringAppsBackKeyPrefix.Length : MoveAppsKeyPrefix.Length)..];
        bool moved = false;
        if (!bringBack && action.StartsWith("all:", StringComparison.Ordinal))
        {
            if (!_movingApp && !_editMode)
            {
                if (!IsVisible) AppWindowMover.CaptureForeground();
                RefreshBatch();
                if (action == (_batch.BringBack ? "all:return" : "all:send"))
                    moved = await MoveBatchAsync();
            }
            bool ready = !_movingApp && !_editMode && _batch.WindowCount > 0;
            return new(ready ? (_batch.BringBack ? "Bring Back" : "Move All") : null,
                ready ? (_batch.BringBack ? "return" : "send") : null, _batch.Destination is not null, moved);
        }

        // Keep existing one-app Stream Deck profiles working independently of the batch button.
        var selection = bringBack ? _bringAppsBack : _moveApps;
        if (!_movingApp && !_editMode)
        {
            if (action is "next" or "status")
                selection.Refresh(selection.App?.Executable, cycle: action == "next");
            else if (selection.App is not null && action == "move:" + selection.Token)
                moved = await MoveSelectedAppAsync(selection);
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
        RefreshBatch();
        return success;
    }
}

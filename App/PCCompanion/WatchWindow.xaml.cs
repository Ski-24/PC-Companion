using PCCompanion.Watch;
using System.Windows;
using System.Windows.Threading;

namespace PCCompanion;

internal partial class WatchWindow : Window
{
    private readonly WatchRemote _remote;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private sealed record Device(string Digest) { public string Label => $"Watch · {Digest[..8]}"; }
    private string[] _shown = [];
    private string? _displayed;
    private Pairings? _clients;
    private string? _networkProblem;

    internal WatchWindow(WatchRemote remote)
    {
        InitializeComponent();
        _remote = remote;
        _timer.Tick += (_, _) => Render();
        Closed += (_, _) => { _timer.Stop(); _clients?.Close(); };
        Loaded += OnRefresh;
        Render();
        _timer.Start();
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        Refresh.IsEnabled = false;
        var selected = (Networks.SelectedItem as LocalNetwork)?.Key ?? AppSettings.Current.WatchNetwork;
        Render();
        var scan = await Task.Run(WindowsNetworks.Scan);
        _networkProblem = scan.Problem;
        Networks.ItemsSource = scan.Choices;
        Networks.SelectedItem = scan.Choices.Find(n => n.Key == selected) ?? scan.Choices.FirstOrDefault();
        Refresh.IsEnabled = true;
        Render();
    }

    private void Render()
    {
        var session = _remote.Current;
        Networks.IsEnabled = !_remote.Enabled && Refresh.IsEnabled;
        Toggle.Content = _remote.Enabled ? "Disable remote" : "Enable remote";
        Toggle.IsEnabled = _remote.Enabled || (Refresh.IsEnabled && Networks.SelectedItem != null);
        Status.Text = session != null ? "Remote on · Private network" :
            !Refresh.IsEnabled ? "Checking Windows networks…" :
            _remote.Enabled ? _remote.Status :
            _networkProblem != null ? $"Off · {_networkProblem}" : "Off";
        PairPanel.Visibility = session == null ? Visibility.Collapsed : Visibility.Visible;
        _clients = session?.Clients;
        if (session == null || _clients == null) return;
        Address.Text = session.Address;
        int seconds = _clients.SecondsRemaining;
        Pair.Content = seconds > 0 ? $"Cancel pairing  ·  {seconds / 60}:{seconds % 60:00}" : "Open pairing for 2 minutes";
        Verification.Visibility = seconds > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Match the three rows on the Watch for comparison.
        Fingerprint.Text = string.Join(Environment.NewLine, Enumerable.Range(0, 3)
            .Select(i => session.Fingerprint.Substring(i * 8, 8).Insert(4, "  ")));
        _displayed = _clients.Pending;
        Code.Text = _displayed != null ? $"Watch code  {_displayed[..8]}  ·  Compare before approving." :
                    _clients.IsOpen ? "Waiting for your Watch…" : "";
        Approve.Visibility = _displayed != null ? Visibility.Visible : Visibility.Collapsed;
        var devices = _clients.Devices;
        if (!_shown.SequenceEqual(devices))
        {
            _shown = devices;
            Devices.ItemsSource = devices.Select(d => new Device(d)).ToList();
            if (devices.Length == 1) Devices.SelectedIndex = 0;
        }
        Count.Text = $"Paired watches ({devices.Length})";
        Devices.Visibility = Revoke.Visibility = devices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Revoke.IsEnabled = Devices.SelectedItem != null;
        Access access = Devices.SelectedItem is Device device ? _clients.Permission(device.Digest) : Access.Volume;
        Extras.Visibility = Devices.SelectedItem == null ? Visibility.Collapsed : Visibility.Visible;
        Power.Visibility = access == Access.Volume ? Visibility.Collapsed : Visibility.Visible;
        Extras.Content = access == Access.Volume ? "Allow controls and trackpad" : "Limit to volume and mute";
        Power.Content = access == Access.Power ? "Disable Shut Down PC" : "Allow Shut Down PC";
    }

    private void OnExtras(object sender, RoutedEventArgs e) => ChangeAccess(false);
    private void OnPower(object sender, RoutedEventArgs e) => ChangeAccess(true);

    private void ChangeAccess(bool power)
    {
        if (_clients == null || Devices.SelectedItem is not Device device) return;
        var previous = _clients.Permission(device.Digest);
        if (power && previous == Access.Volume) return;
        var next = power ? (previous == Access.Power ? Access.Controls : Access.Power) :
            previous == Access.Volume ? Access.Controls : Access.Volume;
        string description = power ? "request a normal Windows shutdown" :
            "control media, outputs, reminders, displays, windows and the mouse";
        if (next > previous && MessageBox.Show(this, $"Allow {device.Label} to {description}?",
                "Apple Watch access", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try { _clients.Allow(device.Digest, next); }
        catch { MessageBox.Show(this, "Could not save Watch access."); }
        Render();
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        try { _remote.Configure(_remote.Enabled ? "" : ((LocalNetwork)Networks.SelectedItem).Key); }
        catch
        {
            MessageBox.Show(this, "The remote is off for this session. Could not save the change. Check the Config folder before restarting.");
        }
        Render();
    }

    private void OnPair(object sender, RoutedEventArgs e)
    {
        if (_clients?.IsOpen == true) _clients.Close();
        else _clients?.Open();
        Render();
    }

    private void OnApprove(object sender, RoutedEventArgs e)
    {
        try { if (_displayed != null) _clients?.Approve(_displayed); }
        catch { MessageBox.Show(this, "Could not save this pairing."); }
        Render();
    }

    private void OnRevoke(object sender, RoutedEventArgs e)
    {
        try { if (Devices.SelectedItem is Device device) _clients?.Revoke(device.Digest); }
        catch { MessageBox.Show(this, "Revocation failed. Disable the remote and check the Config folder."); }
        Render();
    }
}

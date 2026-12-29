using PCCompanion.Watch;
using System.Windows;
using System.Windows.Threading;

namespace PCCompanion;

internal partial class WirelessSettings : System.Windows.Controls.UserControl
{
    private readonly WatchRemote _remote;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private sealed record Device(string Digest) { public string Label => $"Device · {Digest[..8]}"; }
    private string[] _shown = [];
    private string? _displayed;
    private Pairings? _clients;
    private string? _networkProblem;

    internal WirelessSettings(WatchRemote remote)
    {
        InitializeComponent();
        _remote = remote;
        _timer.Tick += (_, _) => Render();
    }

    public void Start()
    {
        if (_timer.IsEnabled) return;
        _timer.Start();
        OnRefresh(this, new RoutedEventArgs());
    }

    public void Stop()
    {
        _timer.Stop();
        _clients?.Close();
        _displayed = null;
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (!Refresh.IsEnabled) return;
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
        // Match the three rows on the device for comparison.
        Fingerprint.Text = string.Join(Environment.NewLine, Enumerable.Range(0, 3)
            .Select(i => session.Fingerprint.Substring(i * 8, 8).Insert(4, "  ")));
        _displayed = _clients.Pending;
        Code.Text = _displayed != null ? $"Device code  {_displayed[..8]}  ·  Compare before approving." :
                    _clients.IsOpen ? "Waiting for your iPhone or Watch…" : "";
        Approve.Visibility = _displayed != null ? Visibility.Visible : Visibility.Collapsed;
        var devices = _clients.Devices;
        if (!_shown.SequenceEqual(devices))
        {
            var previous = (Devices.SelectedItem as Device)?.Digest;
            _rendering = true;
            _shown = devices;
            Devices.ItemsSource = devices.Select(d => new Device(d)).ToList();
            var preferred = Array.IndexOf(devices, previous);
            Devices.SelectedIndex = preferred >= 0 ? preferred : previous == null ? devices.Length - 1 : -1;
            _rendering = false;
        }
        Count.Text = $"Paired devices ({devices.Length})";
        Devices.Visibility = devices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AccessRow.Visibility = Devices.SelectedItem == null ? Visibility.Collapsed : Visibility.Visible;
        if (Devices.SelectedItem is Device current)
        {
            _rendering = true;
            Levels.SelectedIndex = (int)_clients.Permission(current.Digest);
            _rendering = false;
        }
    }

    private bool _rendering;

    private void OnDeviceChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsLoaded && !_rendering) Render();
    }

    private void OnLevelChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_rendering || _clients == null || Devices.SelectedItem is not Device device ||
            Levels.SelectedIndex is < 0 or > 2) return;
        try { _clients.Allow(device.Digest, (Access)Levels.SelectedIndex); }
        catch { MessageBox.Show("Could not save device access."); }
        Render();
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        try { _remote.Configure(_remote.Enabled ? "" : ((LocalNetwork)Networks.SelectedItem).Key); }
        catch
        {
            MessageBox.Show("The remote is off for this session. Could not save the change. Check the Config folder before restarting.");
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
        try
        {
            var code = _displayed;
            if (code != null && _clients?.Approve(code) == true)
            {
                Render();
                Devices.SelectedIndex = Array.IndexOf(_shown, code);
            }
        }
        catch { MessageBox.Show("Could not save this pairing."); }
        Render();
    }

    private void OnRevoke(object sender, RoutedEventArgs e)
    {
        try { if (Devices.SelectedItem is Device device) _clients?.Revoke(device.Digest); }
        catch { MessageBox.Show("Revocation failed. Disable the remote and check the Config folder."); }
        Render();
    }
}

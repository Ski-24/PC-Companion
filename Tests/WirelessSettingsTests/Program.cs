using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCCompanion;
using PCCompanion.Watch;

// Exercise the actual popup section and pairing store in an invisible WPF window.
// No listener, configuration changes, native input or system power service.
internal static class Program
{
    [STAThread]
    static void Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var remote = new WatchRemote();
        var section = new WirelessSettings(remote);
        var canvas = new Canvas { Width = 420, Height = 850 };
        canvas.Children.Add(section);
        var host = new Window { Content = canvas, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            section.Start();
            Until(() => section.Toggle.IsEnabled);
            Check(!remote.Enabled && section.PairPanel.Visibility == Visibility.Collapsed, "off by default");
            Click(section.Toggle);
            Check(remote.Enabled && section.Address.Text == remote.Current!.Address, "address in popup");
            var clients = remote.Current!.Clients;
            var before = section.ActualHeight;
            Click(section.Pair);
            string code = new('B', 64);
            Check(clients.Request(code) == 202, "pairing available");
            Until(() => section.Approve.IsVisible);
            Check(section.ActualHeight > before && section.ActualWidth == 388 && section.Code.Text.Contains("BBBBBBBB"),
                "panel expands with matching code");
            Click(section.Approve);
            Check(clients.Permission(code) == Access.Power && section.Levels.SelectedIndex == 2, "single full grant");
            section.Levels.SelectedIndex = 0;
            Check(clients.Permission(code) == Access.Volume, "limit selected device");
            section.Devices.SelectedIndex = 0;
            Check(section.Levels.SelectedIndex == 1, "pre-existing device retains controls");
            section.Devices.SelectedIndex = 1;
            Click(section.Revoke);
            Check(clients.Devices.SequenceEqual([WatchRemote.Existing]), "revoke just the new device");
            Click(section.Pair);
            section.Stop();
            Check(!clients.IsOpen && remote.Enabled, "closing settings ends pairing and leaves remote on");
        }
        finally { section.Stop(); host.Close(); }
    }

    static void Until(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.Elapsed.TotalSeconds > 8) throw new TimeoutException();
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            Thread.Sleep(10);
        }
    }

    static void Click(Button button)
    {
        if (!button.IsEnabled) throw new InvalidOperationException(button.Content.ToString());
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        button.UpdateLayout();
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}

namespace PCCompanion
{
    internal sealed class AppSettings
    {
        public static AppSettings Current { get; } = new();
        public string WatchNetwork => "";
    }
}

namespace PCCompanion.Watch
{
    internal record LocalNetwork(string Key, string Label);
    internal static class WindowsNetworks
    {
        public static (List<LocalNetwork> Choices, string? Problem) Scan() => ([new("test", "Simulated")], null);
    }
    internal sealed class WatchRemote
    {
        public static readonly string Existing = new('A', 64);
        internal record Session(string Address, string Fingerprint, Pairings Clients);
        public Session? Current { get; private set; }
        public bool Enabled => Current != null;
        public string Status => "";
        public void Configure(string key) => Current = key == "" ? null :
            new("192.168.1.3", new string('C', 24),
                new Pairings([Existing], (_, _) => { }, TimeProvider.System, new() { [Existing] = Access.Controls }));
    }
}

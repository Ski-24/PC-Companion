using System.Diagnostics;

namespace PCCompanion.Watch;

// Lifetime is owned by the tray. Profile queries, TLS startup and COM work
// stay off the dispatcher. Disabled installations create no audio or web host.
internal sealed class WatchRemote : IDisposable
{
    public sealed record Session(string Address, string Fingerprint, Pairings Clients);
    private volatile Session? _current;
    private volatile string _status = "Off";
    private CancellationTokenSource? _stop;
    private Task _lifetime = Task.CompletedTask;
    public Session? Current => _current;
    public string Status => _status;
    public bool Enabled => _stop != null;

    private readonly Action _onOutputChanged;

    public WatchRemote(Action onOutputChanged)
    {
        _onOutputChanged = onOutputChanged;
        AppSettings.ResetCompleted += Stop;
        if (!string.IsNullOrWhiteSpace(AppSettings.Current.WatchNetwork))
            Start(AppSettings.Current.WatchNetwork);
    }

    public void Configure(string network)
    {
        Stop();
        AppSettings.SetWatchNetwork(network);
        if (network.Length > 0) Start(network);
    }

    private void Start(string selected)
    {
        _status = "Checking private network…";
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        var previous = _lifetime;
        _lifetime = Task.Run(async () =>
        {
            await previous;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var scan = WindowsNetworks.Scan();
                    var network = scan.Choices.Find(n => n.Key == selected);
                    token.ThrowIfCancellationRequested();
                    if (network != null) await Listen(network, token);
                    else _status = scan.Problem ?? "Waiting for the selected Private network.";
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch { _status = "Unavailable. Check the network, audio, storage and port 47832."; }
                if (!token.IsCancellationRequested)
                    await Task.Delay(3000, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        });
    }

    private async Task Listen(LocalNetwork network, CancellationToken token)
    {
        using var identity = new WatchIdentity();
        var session = new Session(network.Address.ToString(), identity.Fingerprint, identity.Clients);
        using var audio = new WindowsOutput(_onOutputChanged);
        long verified = Stopwatch.GetTimestamp();
        var server = new WatchServer(identity.Clients, new AudioControl(audio, TimeProvider.System),
            peer => !token.IsCancellationRequested && _current == session && network.Allows(peer) &&
                    Stopwatch.GetElapsedTime(Interlocked.Read(ref verified)) < TimeSpan.FromSeconds(7));
        using var host = server.Build(network.Address, identity.Certificate);
        token.ThrowIfCancellationRequested();
        await host.StartAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            _current = session;
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(3000, token);
                if (!WindowsNetworks.Scan().Choices.Contains(network) ||
                    identity.Certificate.NotAfter.ToUniversalTime() < DateTime.UtcNow.AddDays(1)) break;
                Interlocked.Exchange(ref verified, Stopwatch.GetTimestamp());
            }
        }
        finally
        {
            _current = null;
            identity.Clients.Close();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await host.StopAsync(limit.Token);
        }
    }

    private void Stop()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
        _current?.Clients.Close();
        _current = null;
        _status = "Off";
    }

    public void Dispose()
    {
        AppSettings.ResetCompleted -= Stop;
        Stop();
    }
}

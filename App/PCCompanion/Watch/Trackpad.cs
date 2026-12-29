namespace PCCompanion.Watch;

internal sealed record PadEvent(string Ticket, string Action, int X = 0, int Y = 0);

internal sealed class Trackpad : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly Func<string, int, int, bool> _send;
    private readonly ITimer _timer;
    private string? _owner;
    private string? _ticket;
    private long _last;
    private bool _held;
    private bool _stopped;

    public Trackpad(TimeProvider clock, Func<string, int, int, bool> send)
    {
        _clock = clock;
        _send = send;
        _timer = clock.CreateTimer(_ => Expire(), null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
    }

    public void Expire()
    {
        lock (_gate)
            if (_owner != null && _clock.GetElapsedTime(_last) >= TimeSpan.FromMilliseconds(1200))
                Release();
    }

    private void Release()
    {
        if (_held) _held = !_send("up", 0, 0);
        _ticket = null;
        if (!_held) _owner = null;
    }

    public void Forget(string client)
    {
        lock (_gate) if (client == _owner) Release();
    }

    public (int, Receipt?) Handle(string client, PadEvent? input, Func<bool> authorized)
    {
        lock (_gate)
        {
            Expire();
            if (_stopped || !authorized()) return (403, null);
            if (input == null)
            {
                if (_owner != null && _owner != client) return (409, null);
                Release();
                if (_held) return (503, null);
                _owner = client;
            }
            else
            {
                if (_owner != client || _ticket == null || _ticket != input.Ticket) return (409, null);
                var (ticket, action, x, y) = input;
                if (x is < -2048 or > 2048 || y is < -2048 or > 2048 ||
                    (action != "move" && x != 0) || (action is not ("move" or "scroll") && y != 0))
                    return (400, null);
                switch (action)
                {
                    case "close": Release(); return (204, null);
                    case "keep": break;
                    case "move" or "scroll":
                    case "click" or "right" or "down" when !_held:
                    case "up" when _held:
                        if (!_send(action, x, y)) { Release(); return (503, null); }
                        if (action is "down" or "up") _held = action == "down";
                        break;
                    default: return (400, null);
                }
            }
            _last = _clock.GetTimestamp();
            _ticket = Guid.NewGuid().ToString("N");
            return (200, new(_ticket));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped && !_held) return;
            _stopped = true;
            Release();
            _timer.Dispose();
        }
    }
}

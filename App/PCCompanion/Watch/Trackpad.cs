namespace PCCompanion.Watch;

internal sealed record PadEvent(string Ticket, string Action, int X = 0, int Y = 0, int? Sequence = null);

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
    private const int MotionWindow = 3;
    private int _next = 1;
    private readonly Dictionary<int, PadEvent> _pending = new();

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
        _pending.Clear();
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
                var (_, action, x, y, sequence) = input;
                if (x is < -2048 or > 2048 || y is < -2048 or > 2048 ||
                    (action != "move" && x != 0) || (action is not ("move" or "scroll") && y != 0))
                    return (400, null);
                // Optional motion pipelining. Receipts may arrive out of order.
                // Each (ticket, sequence) is consumed once and clicks are barriers.
                if (sequence is int seq)
                {
                    if (action != "move") return (400, null);
                    if (seq < _next || seq - _next >= MotionWindow || !_pending.TryAdd(seq, input))
                        return (409, null);
                    while (_pending.Remove(_next, out var delta))
                    {
                        if (!_send("move", delta.X, delta.Y)) { Release(); return (503, null); }
                        _next++;
                        _last = _clock.GetTimestamp();
                    }
                    return (200, new(_ticket, MotionWindow));
                }
                if (_pending.Count > 0 && action != "close") return (409, null);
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
            _next = 1;
            return (200, new(_ticket, MotionWindow));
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

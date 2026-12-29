namespace PCCompanion.Watch;

internal sealed record PadEvent(string Ticket, string Action, int X = 0, int Y = 0, int? Sequence = null);

internal sealed class Trackpad : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly Func<string, int, int, bool> _send;
    private readonly ITimer _timer;
    private readonly ITimer _frames;
    private int _dx, _dy, _steps;
    private long _frameStart;
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan InputLifetime = TimeSpan.FromMilliseconds(1200);
    private readonly TextEntry? _text;
    private string? _owner;
    private string? _ticket;
    private long _last;
    private bool _held;
    private bool _stopped;
    private const int MotionWindow = 4;
    private int _next = 1;
    private readonly Dictionary<int, PadEvent> _pending = new();

    public Trackpad(TimeProvider clock, Func<string, int, int, bool> send, TextEntry? text = null)
    {
        _text = text;
        _clock = clock;
        _send = send;
        _frames = clock.CreateTimer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer = clock.CreateTimer(_ => Expire(), null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
    }

    // Apply the first part immediately. Spread a network burst over at most
    // two more controller-sized frames. Retain integer remainders, never
    // extrapolate, and drain before a button, wheel, or direction reversal.
    private bool Move(int x, int y)
    {
        if ((_dx * x < 0 || _dy * y < 0 || Math.Abs(_dx + x) > 2048 || Math.Abs(_dy + y) > 2048)
            && !Flush()) return false;
        bool running = _steps > 0;
        _dx += x;
        _dy += y;
        // Keep normal swipes within one trailing frame. Only the larger
        // bursts need two. Front-load half the burst to reduce visible lag.
        int distance = Math.Max(Math.Abs(_dx), Math.Abs(_dy));
        _steps = distance < 8 ? 1 : distance < 24 ? 2 : 3;
        if (running) return true;
        _frameStart = _clock.GetTimestamp();
        if (!Step()) return false;
        if (_steps > 0) _frames.Change(Frame, Frame);
        return true;
    }

    private bool Step()
    {
        int divisor = Math.Min(_steps, 2);
        int x = _dx / divisor, y = _dy / divisor;
        _dx -= x;
        _dy -= y;
        if (--_steps == 0) _frames.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return (x == 0 && y == 0) || _send("move", x, y);
    }

    private bool Flush()
    {
        if (_steps == 0) return true;
        _steps = 1;
        return Step();
    }

    internal void Tick()
    {
        lock (_gate)
        {
            if (_stopped || _steps == 0 || _ticket == null) return;
            if (_clock.GetElapsedTime(_last) >= InputLifetime) { Release(); return; }
            if (_clock.GetElapsedTime(_frameStart) < TimeSpan.FromMilliseconds(10)) return;
            _frameStart = _clock.GetTimestamp();
            if (!Step()) Release();
        }
    }

    public void Expire()
    {
        lock (_gate)
            if (_owner != null && _clock.GetElapsedTime(_last) >=
                (_held || _pending.Count > 0 || _steps > 0 ? InputLifetime : TimeSpan.FromSeconds(3)))
                Release();
    }

    private void Release()
    {
        _text?.Clear();
        if (_steps > 0) _frames.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _dx = _dy = _steps = 0;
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
                // Only a harmless idle renewal may use the longer grace period.
                if (action is not ("close" or "keep") && _clock.GetElapsedTime(_last) >= InputLifetime)
                    return (409, null);
                if (x is < -2048 or > 2048 || y is < -2048 or > 2048 ||
                    (action != "move" && x != 0) || (action is not ("move" or "scroll") && y != 0))
                    return (400, null);
                // Optional motion pipelining. Receipts may arrive out of order.
                // Each (ticket, sequence) is consumed once and clicks are barriers.
                if (action != "keep") _text?.Clear();
                if (sequence is int seq)
                {
                    if (action != "move") return (400, null);
                    if (seq < _next || seq - _next >= MotionWindow || !_pending.TryAdd(seq, input))
                        return (409, null);
                    while (_pending.Remove(_next, out var delta))
                    {
                        if (!Move(delta.X, delta.Y)) { Release(); return (503, null); }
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
                    case "move":
                        if (!Move(x, y)) { Release(); return (503, null); }
                        break;
                    case "scroll":
                    case "click" or "right" or "down" when !_held:
                    case "up" when _held:
                        if (!Flush() || !_send(action, x, y)) { Release(); return (503, null); }
                        if (action is "down" or "up") _held = action == "down";
                        break;
                    default: return (400, null);
                }
            }
            _last = _clock.GetTimestamp();
            _ticket = Guid.NewGuid().ToString("N");
            _next = 1;
            return (200, new(_ticket, MotionWindow, input?.Action == "click" ? _text?.Click(client) : null));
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
            _frames.Dispose();
        }
    }
}

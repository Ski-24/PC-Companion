using System.Security.Cryptography;
using System.Text;

namespace PCCompanion.Watch;

internal sealed record PairRequest(string Digest);

internal enum Access { Volume, Controls, Power }

internal sealed class Pairings(IEnumerable<string> saved, Action<string[], Dictionary<string, Access>> persist,
    TimeProvider clock, Dictionary<string, Access>? permissions = null)
{
    private readonly object _gate = new();
    private string[] _approved = saved.ToArray();
    private Dictionary<string, Access> _permissions = permissions ?? [];
    public event Action<string>? Changed;

    public Access Permission(string client)
    {
        lock (_gate) return _approved.Contains(client) ? _permissions.GetValueOrDefault(client) : Access.Volume;
    }

    public void Allow(string client, Access access)
    {
        lock (_gate)
        {
            if (!_approved.Contains(client)) return;
            var next = new Dictionary<string, Access>(_permissions) { [client] = access };
            persist(_approved, next);
            _permissions = next;
        }
        Changed?.Invoke(client);
    }

    private long? _opened;
    private string? _pending;

    public string[] Devices { get { lock (_gate) return _approved.ToArray(); } }
    public string? Pending { get { lock (_gate) return IsOpen ? _pending : null; } }
    public bool IsOpen => SecondsRemaining > 0;
    public int SecondsRemaining
    {
        get
        {
            lock (_gate)
            {
                if (_opened is not long at) return 0;
                var remaining = TimeSpan.FromMinutes(2) - clock.GetElapsedTime(at);
                return Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
            }
        }
    }

    public void Open()
    {
        lock (_gate)
        {
            _pending = null;
            _opened = clock.GetTimestamp();
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _pending = null;
            _opened = null;
        }
    }

    public int Request(string digest)
    {
        if (!ValidHex(digest)) return 400;
        lock (_gate)
        {
            if (!IsOpen || _pending != null || _approved.Contains(digest) || _approved.Length >= 16)
                return 403;
            _pending = digest;
            return 202;
        }
    }

    public bool Approve(string displayed)
    {
        lock (_gate)
        {
            if (!IsOpen || _pending != displayed || _pending == null) return false;
            // Persist membership and its initial grant together. An older
            // pairing without a saved grant remains volume-only.
            Save([.. _approved, displayed], displayed);
            Close();
            return true;
        }
    }

    public void Revoke(string digest)
    {
        lock (_gate) Save(_approved.Where(value => value != digest).ToArray());
        Changed?.Invoke(digest);
    }

    private void Save(string[] next, string? newlyApproved = null)
    {
        var permissions = _permissions.Where(p => next.Contains(p.Key)).ToDictionary();
        if (newlyApproved != null) permissions[newlyApproved] = Access.Power;
        persist(next, permissions);
        _permissions = permissions;
        _approved = next;
    }

    private static bool ValidHex(string? s) =>
        s is { Length: 64 } && s.All(c => char.IsAsciiHexDigitUpper(c));

    public int Authorize(string header, out string digest)
    {
        digest = "";
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || !ValidHex(header[7..])) return 401;
        digest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(header[7..])));
        lock (_gate)
        {
            if (_approved.Contains(digest)) return 200;
            return Pending == digest ? 202 : 401;
        }
    }
}

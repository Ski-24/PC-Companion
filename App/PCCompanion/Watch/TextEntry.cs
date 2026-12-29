namespace PCCompanion.Watch;

// A successful left click is the only way to obtain a probe. No field values,
// application identities or cursor coordinates are returned to the client.
internal sealed record TextRequest(string Ticket, string? Text = null);
internal sealed record TextOffer(string Ticket, bool Append);
internal sealed record TextTarget(string Binding, bool Append, Func<string, Func<bool>, bool> Insert);

internal sealed class TextEntry(TimeProvider clock, Func<(int X, int Y)?> pointer,
    Func<(int X, int Y)?, TextTarget?> focus)
{
    private sealed record Grant(string Client, string Ticket, long Started, (int X, int Y) Point,
        string? Binding = null);
    private Grant? _grant;
    private readonly SemaphoreSlim _worker = new(1, 1);

    public void Clear() => Interlocked.Exchange(ref _grant, null);

    public string? Click(string client)
    {
        Clear();
        if (pointer() is not { } point) return null;
        var grant = new Grant(client, Guid.NewGuid().ToString("N"), clock.GetTimestamp(), point);
        Volatile.Write(ref _grant, grant);
        return grant.Ticket;
    }

    public async Task<(int, TextOffer?)> Handle(string client, TextRequest request, Func<bool> authorized)
    {
        var grant = Volatile.Read(ref _grant);
        if (!authorized()) return (403, null);
        if (grant == null || grant.Client != client || string.IsNullOrEmpty(request.Ticket) ||
            request.Ticket != grant.Ticket || (grant.Binding == null) != (request.Text == null)) return (409, null);
        // Claim this exact ticket once. A newer click, interruption, close or
        // revocation invalidates even an in-progress provider lookup.
        var claimed = grant with { Ticket = "" };
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _grant, claimed, grant), grant)) return (409, null);
        if (request.Text is { } text && (text.Length is 0 or > 240 ||
            text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))) return (400, null);

        var start = clock.GetTimestamp();
        bool Current() => ReferenceEquals(Volatile.Read(ref _grant), claimed) && authorized() &&
            clock.GetElapsedTime(start) < TimeSpan.FromMilliseconds(950) &&
            clock.GetElapsedTime(grant.Started) < TimeSpan.FromSeconds(grant.Binding == null ? 2 : 90);

        if (request.Text == null) await Task.Delay(95); // let the clicked control acquire focus
        if (!Current() || !_worker.Wait(0)) return (409, null);
        var work = Task.Run<(int, TextOffer?)>(() =>
        {
            try
            {
                if (!Current()) return (409, null);
                var target = focus(grant.Binding == null ? grant.Point : null);
                if (!Current()) return (409, null);
                if (request.Text is { } value)
                    return target?.Binding == grant.Binding && target != null && target.Insert(value, Current)
                        ? (204, null) : (409, null);
                if (target == null) return (204, null);
                var offer = claimed with { Binding = target.Binding, Ticket = Guid.NewGuid().ToString("N"),
                    Started = clock.GetTimestamp() };
                if (!ReferenceEquals(Interlocked.CompareExchange(ref _grant, offer, claimed), claimed))
                    return (409, null);
                return (200, new TextOffer(offer.Ticket, target.Append));
            }
            catch (Exception) { return (409, null); } // UIA providers can disappear during navigation.
            finally { _worker.Release(); }
        });
        try { return await work.WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (TimeoutException)
        {
            Interlocked.CompareExchange(ref _grant, null, claimed);
            return (409, null);
        }
    }
}

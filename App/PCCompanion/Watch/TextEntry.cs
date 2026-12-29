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
        var budget = TimeSpan.FromMilliseconds(request.Text == null ? 1650 : 950);
        bool Current() => ReferenceEquals(Volatile.Read(ref _grant), claimed) && authorized() &&
            clock.GetElapsedTime(start) < budget &&
            clock.GetElapsedTime(grant.Started) < TimeSpan.FromSeconds(grant.Binding == null ? 3 : 90);

        // Chrome may construct its accessibility tree only after focus changes.
        // Retry observation only. Never queue an insertion or repeat a click.
        int[] waits = request.Text == null ? [70, 120, 220, 360] : [0];
        foreach (int delay in waits)
        {
            if (delay > 0) await Task.Delay(delay);
            if (!Current()) return (409, null);
            if (!_worker.Wait(0)) continue;
            var work = Task.Run<(int, TextOffer?)>(() =>
            {
                try
                {
                    if (!Current()) return (409, null);
                    var target = focus(grant.Binding == null ? grant.Point : null);
                    if (!Current()) return (409, null);
                    if (request.Text is { } value)
                        return target != null && target.Binding == grant.Binding && target.Insert(value, Current)
                            ? (204, null) : (409, null);
                    if (target == null) return (204, null);
                    var offer = claimed with { Binding = target.Binding, Ticket = Guid.NewGuid().ToString("N"),
                        Started = clock.GetTimestamp() };
                    if (!ReferenceEquals(Interlocked.CompareExchange(ref _grant, offer, claimed), claimed))
                        return (409, null);
                    return (200, new TextOffer(offer.Ticket, target.Append));
                }
                catch (Exception) { return request.Text == null ? (204, null) : (409, null); }
                finally { _worker.Release(); }
            });
            try
            {
                var remaining = budget - clock.GetElapsedTime(start);
                var result = await work.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
                if (result.Item1 != 204 || request.Text != null) return result;
            }
            catch (TimeoutException)
            {
                Interlocked.CompareExchange(ref _grant, null, claimed);
                return (409, null);
            }
        }
        return request.Text == null ? (204, null) : (409, null);
    }
}

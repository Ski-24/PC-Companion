using System.Text.Json.Serialization;

namespace PCCompanion.Watch;

// Only host-issued choices can be invoked. Binding stays on the PC, including app paths.
internal sealed record Choice(string Id, string Label, bool? On = null, int? Value = null,
    int? Min = null, int? Max = null, string? Target = null,
    [property: JsonIgnore] string? Binding = null);

internal sealed record IqamaTime(string Name, long At, bool Calculated = false);
internal sealed record IqamaPlan(bool Enabled, IqamaTime[] Times);

internal sealed record RemoteTheme(string Name, string Background, string Card, string Button, string Text, string Accent);
internal sealed record Panel(Choice[] Items, string? Display = null, string? Prayer = null,
    string? Countdown = null, string? Ticket = null, IqamaPlan? Iqama = null,
    Dictionary<string, string[]>? Options = null, RemoteTheme[]? Themes = null,
    RemoteTheme? Theme = null, bool? Use24Hour = null);
internal sealed record Selection(string Ticket, string Id, string? Target, int? Value);
internal sealed record PowerRequest(string Action, string Ticket);
internal sealed record Receipt(string Ticket, int? MotionWindow = null, string? TextProbe = null);
internal interface IPanelSource
{
    Task<Panel> Read(string page);
    Task<bool> Apply(Choice choice, int? value, Func<bool> current);
}

internal sealed class ControlPanel(IPanelSource source, TimeProvider clock, Action shutdown)
{
    private sealed record Grant(string Page, Panel Snapshot, long Start);
    private readonly Dictionary<string, Grant> _grants = new();
    private readonly Dictionary<string, (string Token, long Start)> _confirm = new();
    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly object _gate = new();

    public async Task<Panel> Read(string client, string page, bool power)
    {
        var data = await source.Read(page);
        if (page == "controls")
        {
            var items = new List<Choice>(data.Items) { new("pad", "Trackpad") };
            if (power) items.Add(new("shutdown", "Shut Down PC"));
            data = data with { Items = items.ToArray() };
        }
        data = data with { Ticket = Guid.NewGuid().ToString("N") };
        lock (_gate) _grants[client] = new(page, data, clock.GetTimestamp());
        return data;
    }

    private bool Fresh(long start) => clock.GetElapsedTime(start) < TimeSpan.FromSeconds(6);

    public async Task<(int, Panel?)> Change(string client, Selection edit, Func<bool> authorized, bool power)
    {
        if (string.IsNullOrEmpty(edit.Id) || edit.Id is "shutdown" or "pad") return (400, null);
        if (!_changing.Wait(0)) return (409, null);
        try
        {
            Grant grant;
            lock (_gate)
            {
                if (!_grants.TryGetValue(client, out var found) || found.Snapshot.Ticket != edit.Ticket ||
                    !Fresh(found.Start)) return (409, null);
                grant = found;
                _grants.Remove(client);
            }
            var choice = grant.Snapshot.Items.FirstOrDefault(c => c.Id == edit.Id);
            if (choice == null || choice.Target != edit.Target) return (409, null);
            if (edit.Value.HasValue != choice.Value.HasValue ||
                edit.Value is int value && (choice.Min == null || choice.Max == null ||
                value < choice.Min || value > choice.Max)) return (400, null);

            var live = await source.Read(grant.Page);
            bool Current() => Fresh(grant.Start) && authorized();
            if (!Current() || !live.Items.Contains(choice)) return (409, null);
            lock (_gate) _grants.Clear();
            if (!await source.Apply(choice, edit.Value, Current)) return (409, null);
            return (200, await Read(client, grant.Page, power));
        }
        finally { _changing.Release(); }
    }

    // Deliberately synchronous. Never enqueue power behind another operation.
    public (int, Receipt?) Power(string client, PowerRequest request, Func<bool> authorized)
    {
        if (!Monitor.TryEnter(_gate)) return (409, null);
        try
        {
            if (!authorized()) return (403, null);
            if (request.Action == "prepare")
            {
                if (!_grants.TryGetValue(client, out var g) || g.Snapshot.Ticket != request.Ticket ||
                    !Fresh(g.Start) || !g.Snapshot.Items.Any(c => c.Id == "shutdown")) return (409, null);
                _grants.Remove(client);
                var token = Guid.NewGuid().ToString("N");
                _confirm[client] = (token, clock.GetTimestamp());
                return (200, new(token));
            }
            if (request.Action is not ("cancel" or "confirm")) return (400, null);
            if (!_confirm.TryGetValue(client, out var pending) || pending.Token != request.Ticket) return (409, null);
            _confirm.Remove(client);
            if (request.Action == "cancel") return (204, null);
            if (!Fresh(pending.Start) || !authorized() || !_changing.Wait(0)) return (409, null);
            try { shutdown(); return (204, null); }
            finally { _changing.Release(); }
        }
        finally { Monitor.Exit(_gate); }
    }

    public void Forget(string client)
    {
        lock (_gate) { _confirm.Remove(client); _grants.Remove(client); }
    }
}

namespace PCCompanion.Watch;

internal sealed record Output(string Id, string Name, int Volume, bool Muted, long Generation);
internal sealed record AudioState(string OutputId, string Name, int Volume, bool Muted, string Ticket);
internal sealed record AudioWrite(string OutputId, string Ticket, int? Volume, bool? Muted);

internal interface IOutputControl
{
    Output Read();
    // Fail closed if the active output or its level changed before the write.
    bool TryApply(Output expected, AudioWrite write);
}

internal sealed class AudioControl(IOutputControl hardware, TimeProvider clock)
{
    private sealed record Grant(string Ticket, Output Output, long Issued);
    private readonly Dictionary<string, Grant> _grants = new();
    private readonly object _gate = new();

    // One short-lived, single-use grant per paired client. A read supersedes
    // earlier reads (including before a reconnect). Restart loses every grant.
    public (int Status, AudioState? State) Execute(string client, AudioWrite? write, Func<bool> authorized)
    {
        lock (_gate)
        {
            if (!authorized()) return (401, null);
            Output output;
            if (write != null)
            {
                if (!Valid(write)) return (400, null);
                if (!_grants.TryGetValue(client, out var grant) || grant.Ticket != write.Ticket ||
                    grant.Output.Id != write.OutputId || clock.GetElapsedTime(grant.Issued) > TimeSpan.FromSeconds(6))
                    return (409, null);

                // Consume before touching Core Audio, even on failure or a no-op.
                _grants.Clear();
                if (!hardware.TryApply(grant.Output, write)) return (409, null);
                // A default switch and return between the setter and readback
                // must not give the rest of the previous turn a new ticket.
                output = hardware.Read();
                if (output.Id != grant.Output.Id || output.Generation != grant.Output.Generation)
                    return (409, null);
            }
            else
            {
                _grants.Remove(client);
                output = hardware.Read();
            }

            string ticket = Guid.NewGuid().ToString("N");
            _grants[client] = new(ticket, output, clock.GetTimestamp());
            return (200, new(output.Id, output.Name, output.Volume, output.Muted, ticket));
        }
    }

    private static bool Valid(AudioWrite write) =>
        !string.IsNullOrWhiteSpace(write.OutputId) && Guid.TryParseExact(write.Ticket, "N", out _) &&
        (write.Volume.HasValue || write.Muted.HasValue) && write.Volume is not (< 0 or > 100);
}

using PCCompanion;
using PCCompanion.Watch;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

int passed = 0;
void Check(string message, bool condition)
{
    if (!condition) throw new Exception("FAIL " + message);
    Console.WriteLine("PASS " + message);
    passed++;
}

var local = new LocalNetwork("test", "test", IPAddress.Parse("192.168.1.4"), IPAddress.Parse("255.255.255.0"));
var adapter = new AdapterAddress(3, "id", "LAN", local.Address, local.Mask);
var home = new ConnectionProfile(3, "Home", 1);
var guest = home with { Category = 0 };
Check("wired and wireless adapters", NetworkScan.Supported(NetworkInterfaceType.GigabitEthernet) &&
    NetworkScan.Supported(NetworkInterfaceType.Ethernet) && NetworkScan.Supported(NetworkInterfaceType.Wireless80211) &&
    NetworkScan.Supported(NetworkInterfaceType.FastEthernetT) && NetworkScan.Supported(NetworkInterfaceType.FastEthernetFx));
Check("ignore tunnels and loopback", !NetworkScan.Supported(NetworkInterfaceType.Tunnel) &&
    !NetworkScan.Supported(NetworkInterfaceType.Loopback));
var blocked = NetworkScan.Match([guest], [adapter]);
Check("Public LAN stays off and explains why", blocked.Choices.Count == 0 && blocked.Problem!.Contains("Public"));
Check("cannot borrow another adapter's Private profile", NetworkScan.Match([home with { Index = 5 }], [adapter]).Choices.Count == 0);
Check("conflicting profiles fail closed", NetworkScan.Match([guest, home], [adapter]).Choices.Count == 0);
Check("missing profile fails closed", NetworkScan.Match([], [adapter]).Choices.Count == 0);
Check("domain and unknown profiles fail closed", new[] { 2, -1 }.All(category =>
    NetworkScan.Match([home with { Category = category }], [adapter]).Choices.Count == 0));
Check("no wildcard subnet", NetworkScan.Match([home], [adapter with { Mask = IPAddress.Any }]).Choices.Count == 0);
var linkLocal = adapter with { Address = IPAddress.Parse("169.254.1.2") };
var noAddress = NetworkScan.Match([home], [linkLocal]);
Check("no home IPv4 is distinct from Public", noAddress.Choices.Count == 0 && noAddress.Problem!.Contains("IPv4"));
var ready = NetworkScan.Match([guest with { Index = 7 }, home], [linkLocal, adapter, adapter with { Index = 7 }]);
Check("refresh finds only the matching Private adapter and retains its key", ready.Problem == null &&
    ready.Choices.Count == 1 && ready.Choices[0].Key == "id|Home" && ready.Choices[0].Address.Equals(local.Address));
Check("same private subnet", local.Allows(IPAddress.Parse("192.168.1.5")));
foreach (var peer in new[] { "192.168.0.4", "192.169.1.5", "172.32.2.2", "8.8.8.8", "::1", "127.0.0.1" })
    Check("rejects " + peer, !local.Allows(IPAddress.Parse(peer)));
var examples = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "watch-v1.json"))).RootElement;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var example = examples.GetProperty("state").Deserialize<AudioState>(json)!;
Check("shared turn and tap examples", examples.GetProperty("turn").Deserialize<AudioWrite>(json) ==
    new AudioWrite(example.OutputId, example.Ticket, 43, null) &&
    examples.GetProperty("tap").Deserialize<AudioWrite>(json) == new AudioWrite(example.OutputId, example.Ticket, null, true));

var time = new Clock();
string[] stored = [];
var clients = new Pairings([], devices => stored = devices, time);
var fake = new FakeOutput();
void ExerciseCycle(string phase)
{
    var start = fake.State;
    var result = AudioCycle.TrySwitchNext([1, 2], 1, start.Id, _ => ["B"], id =>
    {
        fake.State = new(id, "Other", 9, false, start.Generation + 1);
        return true;
    });
    Check("configured cycle " + phase, result?.EndpointId == "B" && fake.State.Id == "B");
}
ExerciseCycle("with remote off");
fake.State = new("A", "Desk", 42, false, 1);
var audio = new AudioControl(fake, time);
bool allowed = true;
using var key = RSA.Create(3072);
using var identity = WatchServer.CreateCertificate(key);
using var renewal = WatchServer.CreateCertificate(key);
Check("renewal keeps identity", !identity.RawData.SequenceEqual(renewal.RawData) &&
      identity.GetPublicKey().SequenceEqual(renewal.GetPublicKey()));
using var host = new WatchServer(clients, audio, peer => IPAddress.IsLoopback(peer) && allowed)
    .Build(IPAddress.Loopback, identity);
await host.StartAsync();
try
{
    if (args.Contains("--interop"))
    {
        // Test-only host. Bind exclusively to loopback and talk to one test
        // client with a fresh certificate. No persistent keys or Windows APIs.
        clients.Open();
        Console.WriteLine("READY " + WatchServer.Fingerprint(key));
        for (int i = 0; i < 600; i++)
        {
            if (clients.Pending is { } code) clients.Approve(code);
            await Task.Delay(100);
        }
        return;
    }

    using var http = new HttpClient(new HttpClientHandler
    {
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            cert != null && cert.RawData.SequenceEqual(identity.RawData)
    }) { BaseAddress = new Uri($"https://127.0.0.1:{WatchServer.Port}/v1/") };
    string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    string digest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));
    async Task Status(string name, Task<HttpResponseMessage> operation, int expected)
    {
        using var response = await operation;
        Check($"{name} ({(int)response.StatusCode})", (int)response.StatusCode == expected);
    }
    async Task<AudioState> Read() => (await http.GetFromJsonAsync<AudioState>("audio"))!;
    Task<HttpResponseMessage> Request() => http.PostAsJsonAsync("pair", new { digest });
    Task<HttpResponseMessage> Turn(AudioState s, int value) =>
        http.PostAsJsonAsync("audio", new { s.OutputId, s.Ticket, volume = value });
    Task<HttpResponseMessage> Raw(string raw) => http.PostAsync("audio", new StringContent(raw, Encoding.UTF8, "application/json"));

    await Status("no authentication", http.GetAsync("audio"), 401);
    await Status("pairing closed", Request(), 403);
    clients.Open();
    Check("pairing countdown starts at two minutes", clients.SecondsRemaining == 120);
    await Status("malformed digest", http.PostAsJsonAsync("pair", new { digest = "x" }), 400);
    await Status("pairing request", Request(), 202);
    Check("wrong approval rejected", !clients.Approve("other"));
    time.Advance(119);
    Check("pending request during last second", clients.SecondsRemaining == 1 && clients.Pending == digest);
    time.Advance(1);
    Check("expired approval rejected", clients.SecondsRemaining == 0 && clients.Pending == null && !clients.Approve(digest));
    clients.Open();
    await Status("new pairing", Request(), 202);
    http.DefaultRequestHeaders.Authorization = new("Bearer", secret);
    await Status("pending Watch cannot control audio", http.GetAsync("audio"), 202);
    Check("no access before approval", fake.Reads == 0 && clients.Approve(digest) && stored.SequenceEqual([digest]));
    allowed = false;
    await Status("network change blocks existing connection", http.GetAsync("audio"), 403);
    allowed = true;
    await Status("no general commands", http.PostAsJsonAsync("command", new { flag = "--switch-audio" }), 404);
    await Status("no query commands", http.GetAsync("audio?mute=true"), 400);
    await Status("no body", http.PostAsync("audio", null), 400);
    await Status("malformed JSON", Raw("{"), 400);
    await Status("no nulls", Raw("""{"muted":null}"""), 400);
    await Status("no duplicate keys", Raw("""{"muted":false,"muted":true}"""), 400);
    await Status("no extra fields", Raw("""{"command":"unknown"}"""), 400);
    await Status("missing target", Raw("""{"volume":40}"""), 400);
    var first = await Read();
    await Status("no value", http.PostAsJsonAsync("audio", new { first.OutputId, first.Ticket }), 400);
    await Status("no negative volume", Turn(first, -1), 400);
    await Status("no overflow", Turn(first, 101), 400);
    var next = await Read();
    await Status("older request after refresh", Turn(first, 80), 409);
    var response = await Turn(next, 44);
    var applied = (await response.Content.ReadFromJsonAsync<AudioState>())!;
    Check("confirmed absolute volume", applied.Volume == 44 && fake.State.Volume == 44);
    await Status("replay", Turn(next, 90), 409);
    await Status("explicit mute", http.PostAsJsonAsync("audio", new { applied.OutputId, applied.Ticket, muted = true }), 200);
    Check("mute keeps volume", fake.State is { Muted: true, Volume: 44 });
    var before = await Read();
    fake.State = fake.State with { Volume = 8 };
    await Status("external volume change", Turn(before, 45), 409);
    before = await Read();
    fake.State = fake.State with { Generation = 2 };
    await Status("A to B to A between reads", Turn(before, 45), 409);
    before = await Read();
    ExerciseCycle("with remote on");
    await Status("moved endpoint", Turn(before, 90), 409);
    Check("new output untouched", fake.State.Volume == 9 && !fake.State.Muted);
    before = await Read();
    fake.SwitchBackBeforeReadback = true;
    await Status("switch away and back after the setter invalidates the next turn", Turn(before, 10), 409);
    await Status("old ticket remains spent after interrupted readback", Turn(before, 80), 409);
    Check("no replay on return to original endpoint", (await Read()).Volume == 10);
    before = await Read();
    time.Advance(7);
    await Status("late write expires", Turn(before, 70), 409);
    before = await Read();
    var restarted = new AudioControl(fake, time);
    var credentials = new Pairings(stored, _ => { }, time);
    Check("restart keeps pairing only", credentials.Authorize("Bearer " + secret, out _) == 200 &&
        restarted.Execute(digest, new AudioWrite(before.OutputId, before.Ticket, 70, null), () => true).Status == 409);
    Check("disconnect before execution", audio.Execute(digest,
        new AudioWrite(before.OutputId, before.Ticket, 88, null), () => false).Status == 401);
    var race = await Task.WhenAll(Turn(before, 13), Turn(before, 20));
    Check("only one simultaneous request succeeds", race.Count(r => r.IsSuccessStatusCode) == 1 &&
          race.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1);
    string other = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    string otherDigest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(other)));
    clients.Open();
    Check("approve a second Watch", clients.Request(otherDigest) == 202 && clients.Approve(otherDigest));
    clients.Revoke(digest);
    await Status("revoked read", http.GetAsync("audio"), 401);
    await Status("revoked mutation", Turn(before, 100), 401);
    Check("revocation persisted", stored.SequenceEqual([otherDigest]));
    http.DefaultRequestHeaders.Authorization = new("Bearer", other);
    await Status("other Watch still paired", http.GetAsync("audio"), 200);
    Console.WriteLine($"{passed} Watch checks passed. Real loopback HTTPS, simulated Windows output.");
}
finally { await host.StopAsync(); }

sealed class Clock : TimeProvider
{
    private long _now;
    public override long GetTimestamp() => _now;
    public void Advance(int seconds) => _now += seconds * TimestampFrequency;
}

sealed class FakeOutput : IOutputControl
{
    public int Reads { get; private set; }
    public bool SwitchBackBeforeReadback { get; set; }
    public Output State = new("A", "Desk", 42, false, 1);
    public Output Read() { Reads++; return State; }

    public bool TryApply(Output expected, AudioWrite write)
    {
        if (State != expected || State.Id != write.OutputId) return false;
        State = State with { Volume = write.Volume ?? State.Volume, Muted = write.Muted ?? State.Muted };
        if (SwitchBackBeforeReadback)
        {
            // Simulate two default-output notifications after the setter's last check.
            State = State with { Generation = State.Generation + 2 };
            SwitchBackBeforeReadback = false;
        }
        return true;
    }
}

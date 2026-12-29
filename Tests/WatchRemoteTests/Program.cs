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
Dictionary<string, Access> grants = [];
var clients = new Pairings([], (devices, levels) => (stored, grants) = (devices, levels), time);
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
var source = new FakePanel(fake);
int shutdowns = 0;
var panel = new ControlPanel(source, time, () => shutdowns++);
var inputs = new List<string>();
string? fieldId = "input-A";
var typed = new List<string>();
var textEntry = new TextEntry(time, () => (42, 14), point =>
    fieldId == null || point is not (null or (42, 14)) ? null :
        new TextTarget(fieldId, false, (value, valid) =>
        {
            if (!valid()) return false;
            typed.Add(value);
            return true;
        }));
using var pad = new Trackpad(time, (action,x,y) => { inputs.Add(action); return true; }, textEntry);
clients.Changed += panel.Forget;
clients.Changed += pad.Forget;
using var host = new WatchServer(clients, audio, peer => IPAddress.IsLoopback(peer) && allowed, panel, pad, textEntry)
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
    Check("one approval persists full access", grants.GetValueOrDefault(digest) == Access.Power &&
        clients.Permission(digest) == Access.Power && !clients.IsOpen);
    Check("full access survives restart", new Pairings(stored, (_, _) => { }, time, grants).Permission(digest) == Access.Power);
    Check("legacy pairing stays restricted", new Pairings(stored, (_, _) => { }, time).Permission(digest) == Access.Volume);
    var unsavedPairing = new Pairings([], (_, _) => throw new IOException(), time);
    unsavedPairing.Open();
    unsavedPairing.Request(digest);
    try { unsavedPairing.Approve(digest); } catch (IOException) { }
    Check("failed persistence grants no access", unsavedPairing.Devices.Length == 0 && unsavedPairing.Pending == digest &&
        unsavedPairing.Permission(digest) == Access.Volume);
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
    var credentials = new Pairings(stored, (_, _) => { }, time);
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
    clients.Allow(digest, Access.Controls);
    Check("approve a second Watch", clients.Request(otherDigest) == 202 && clients.Approve(otherDigest));
    Check("approval preserves first device restrictions", grants[digest] == Access.Controls && grants[otherDigest] == Access.Power);
    clients.Revoke(digest);
    Check("revocation removes grant", !grants.ContainsKey(digest));
    await Status("revoked read", http.GetAsync("audio"), 401);
    await Status("revoked mutation", Turn(before, 100), 401);
    Check("revocation persisted", stored.SequenceEqual([otherDigest]));
    http.DefaultRequestHeaders.Authorization = new("Bearer", other);
    await Status("other Watch still paired", http.GetAsync("audio"), 200);
    await Status("full access includes controls immediately", http.GetAsync("controls"), 200);
    clients.Allow(otherDigest, Access.Volume);
    Check("later limit persists", new Pairings(stored, (_, _) => { }, time, grants).Permission(otherDigest) == Access.Volume);
    await Status("volume-only pairing cannot use controls", http.GetAsync("controls"), 403);
    await Status("volume-only pairing cannot move pointer", http.GetAsync("pad"), 403);
    await Status("volume-only pairing cannot type", http.PostAsJsonAsync("text", new { ticket = "x", text = "hi" }), 403);
    await Status("volume-only pairing cannot see settings", http.GetAsync("settings"), 403);
    clients.Allow(otherDigest, Access.Controls);
    async Task<Panel> Page(string page) => (await http.GetFromJsonAsync<Panel>(page))!;
    Task<HttpResponseMessage> Change(Panel state, string id, int? value = null, string target = "main") =>
        value == null ? http.PostAsJsonAsync("control", new {state.Ticket, id, target}) :
                        http.PostAsJsonAsync("control", new {state.Ticket, id, value, target});
    var prefs = await Page("settings");
    Check("settings choice labels", prefs.Options!["theme"][1] == "Light");
    await Status("reject unknown setting", Change(prefs, "network", 0), 409);
    await Status("reject invalid index", Change(await Page("settings"), "theme", 2), 400);
    await Status("reject unknown revision", Change(await Page("settings"), "theme", 1, "other"), 409);
    prefs = await Page("settings");
    source.Theme = 1;
    await Status("reject stale setting after local change", Change(prefs, "theme", 1), 409);
    prefs = await Page("settings");
    await Status("apply issued setting", Change(prefs, "theme", 0), 200);
    await Status("reject replayed selection", Change(prefs, "theme", 1), 409);
    Check("next read reflects fresh setting", (await Page("settings")).Items.Single().Value == 0);

    Check("windowed player accepts additional layout classes", VideoPlayer.IsPlayerRoot("movie_player", "") &&
        VideoPlayer.IsPlayerRoot("", "html5-video-player ytp-large-width-mode playing-mode") &&
        !VideoPlayer.IsPlayerRoot("page", "not-html5-video-player"));
    Check("restrict focused sliders to player controls", VideoPlayer.IsPlayerSlider("ytp-progress-bar foo") &&
        VideoPlayer.IsPlayerSlider("ytp-volume-panel") && !VideoPlayer.IsPlayerSlider("speed-slider"));
    Check("YouTube HTTPS document allowed", VideoPlayer.IsVideo("https://www.youtube.com/watch?v=example"));
    Check("non-video, wrong host, userinfo and insecure documents rejected",
        new[] { "https://youtube.com/results", "http://youtube.com/watch", "https://youtube.com.evil.invalid/watch",
            "https://youtube.com@other.invalid/watch", "https://test@youtube.com/watch", null }.All(u => !VideoPlayer.IsVideo(u)));
    var up = VideoPlayer.Choices("player-A").First();
    var steps = new List<bool>();
    bool Step(bool higher) { steps.Add(higher); return true; }
    Check("only two player intents and no binding in reply", VideoPlayer.Choices("player-A").Length == 2 &&
        !JsonSerializer.Serialize(up, json).Contains("player-A") && VideoPlayer.Choices(null).Length == 0);
    Check("player must remain focused and approved",
        !VideoPlayer.Apply(up, "player-B", () => true, Step) &&
        !VideoPlayer.Apply(up, null, () => true, Step) &&
        !VideoPlayer.Apply(up, "player-A", () => false, Step) &&
        !VideoPlayer.Apply(up with { Id = "key" }, "player-A", () => true, Step) && steps.Count == 0);
    var view = await Page("controls");
    Check("control permission excludes shutdown", !view.Items.Any(x => x.Id == "shutdown"));
    var cycle = examples.GetProperty("cycle").Deserialize<Selection>(json)!;
    var adjustment = examples.GetProperty("adjust").Deserialize<Selection>(json)!;
    Check("shared controls and display examples",
        examples.GetProperty("controls").Deserialize<Panel>(json)!.Ticket == cycle.Ticket &&
        examples.GetProperty("display").Deserialize<Panel>(json)!.Items.Single().Target == adjustment.Target &&
        examples.GetProperty("move").Deserialize<PadEvent>(json)!.Ticket == examples.GetProperty("pad").Deserialize<Receipt>(json)!.Ticket);
    Task<HttpResponseMessage> Cycle(Panel page) => http.PostAsJsonAsync("control", new {page.Ticket, cycle.Id});
    var prior = await Read();
    await Status("cycle", Cycle(view), 200);
    await Status("duplicate cycle", Cycle(view), 409);
    Check("one toggle only", source.Changes == 1);
    var currentAudio = fake.State;
    Task<HttpResponseMessage> Video(Panel page, string id) => http.PostAsJsonAsync("control", new {page.Ticket, id});
    view = await Page("controls");
    await Status("player only volume up", Video(view, "videoUp"), 200);
    await Status("video grant single use", Video(view, "videoUp"), 409);
    Check("video gain is independent", source.Player == 55 && currentAudio == fake.State);
    await Status("player only volume down", Video(await Page("controls"), "videoDown"), 200);
    view = await Page("controls");
    source.Focus = "other";
    await Status("reject player change mid tap", Video(view, "videoUp"), 409);
    source.Focus = null;
    await Status("unfocused player ignored", Video(await Page("controls"), "videoUp"), 409);
    await Status("controller shortcut retired", Video(await Page("controls"), "controller"), 409);
    Check("no master or per app fallback", source.Player == 50 && currentAudio == fake.State);
    await Status("old Crown write after Watch cycle", Turn(prior, 90), 409);
    Check("Watch cycle keeps new level", (await Read()).Volume == 9 && fake.State.Id != prior.OutputId);
    view = await Page("controls");
    fake.State = fake.State with { Id = prior.OutputId };
    await Status("reject Watch cycle after external switch", Cycle(view), 409);
    view = await Page("display");
    await Status("wrong target", Change(view, "brightness", 20, "other"), 409);
    view = await Page("display");
    source.Value = 31;
    await Status("reject stale brightness after tray edit", Change(view, "brightness", 50), 409);
    view = await Page("display");
    source.Display = "other";
    await Status("reject selected monitor swap", Change(view, "brightness", 40), 409);
    source.Display = "main";
    await Status("invalid display value", Change(await Page("display"), "brightness", 101), 400);
    await Status("apply display value", Change(await Page("display"), "brightness", 38), 200);
    Check("correct absolute brightness", source.Value == 38);
    view = await Page("display");
    await Status("cannot invent a display", Change(view, "display.1", target:"unlisted"), 409);
    view = await Page("display");
    await Status("choose display with a PC choice", Change(view, "display.1", target:"other"), 200);
    Check("selected display confirmed by host", source.Display == "other");
    await Status("old monitor grant expires", Change(view, "brightness", 61), 409);
    await Status("retired mode unavailable", Change(await Page("controls"), "couch"), 409);
    source.Display = "main";
    await Status("unavailable dim", Change(await Page("display"), "dim", 5), 409);
    await Status("no power via selection", Change(await Page("controls"), "shutdown"), 400);
    Task<HttpResponseMessage> Power(string action, string ticket) => http.PostAsJsonAsync("power", new {action,ticket});
    async Task<string> Arm()
    {
        var snapshot = await Page("controls");
        using var prepared = await Power("prepare", snapshot.Ticket!);
        prepared.EnsureSuccessStatusCode();
        return (await prepared.Content.ReadFromJsonAsync<Receipt>())!.Ticket;
    }
    await Status("power permission required", Power("prepare", view.Ticket!), 403);
    clients.Allow(otherDigest, Access.Power);
    var arm = await Arm();
    await Status("cancel", Power("cancel", arm), 204);
    await Status("cannot confirm canceled power", Power("confirm", arm), 409);
    arm = await Arm();
    time.Advance(6);
    await Status("expired power", Power("confirm", arm), 409);
    arm = await Arm();
    clients.Allow(otherDigest, Access.Controls);
    clients.Allow(otherDigest, Access.Power);
    await Status("revoking access cancels challenge", Power("confirm", arm), 409);
    Check("zero shutdown calls before valid confirmation", shutdowns == 0);
    arm = await Arm();
    await Status("fake shutdown only", Power("confirm", arm), 204);
    await Status("no repeat shutdown", Power("confirm", arm), 409);
    Check("one fake power call", shutdowns == 1);
    var lease = (await http.GetFromJsonAsync<Receipt>("pad"))!;
    Task<HttpResponseMessage> Pad(string action, Receipt r) => http.PostAsJsonAsync("pad", new {r.Ticket, action});
    await Status("unknown pointer action", Pad("keyboard", lease), 400);
    using var secondary = await Pad("right", lease);
    secondary.EnsureSuccessStatusCode();
    await Status("no duplicate right click", Pad("right", lease), 409);
    Check("one right click reaches the pointer service without a left click", inputs.SequenceEqual(["right"]));
    inputs.Clear();
    lease = (await secondary.Content.ReadFromJsonAsync<Receipt>())!;
    int probes = 0, inserts = 0;
    var delayed = new TextEntry(time, () => (1, 1), point =>
        ++probes < 3 ? null : new TextTarget("delayed", false, (_, valid) => valid() && ++inserts == 1));
    string probeKey = delayed.Click("test")!;
    var (_, delayedOffer) = await delayed.Handle("test", new TextRequest(probeKey), () => true);
    Check("late browser focus is observed without repeating click", delayedOffer != null && probes == 3);
    var insertion = new TextRequest(delayedOffer!.Ticket, "hello");
    Check("one insert after delayed focus", (await delayed.Handle("test", insertion, () => true)).Item1 == 204 &&
        (await delayed.Handle("test", insertion, () => true)).Item1 == 409 && inserts == 1);
    string canceled = delayed.Click("test")!;
    var pendingText = delayed.Handle("test", new TextRequest(canceled), () => true);
    delayed.Clear();
    Check("changed click cancels pending detection", (await pendingText).Item1 == 409);
    Check("right click cannot open keyboard", lease.TextProbe == null);
    async Task<string> LeftClick()
    {
        using var reply = await Pad("click", lease);
        reply.EnsureSuccessStatusCode();
        lease = (await reply.Content.ReadFromJsonAsync<Receipt>())!;
        return lease.TextProbe!;
    }
    Task<HttpResponseMessage> SendText(string ticket, string text) =>
        http.PostAsJsonAsync("text", new { ticket, text });
    async Task<string> Keyboard()
    {
        string probe = await LeftClick();
        using var reply = await http.PostAsJsonAsync("text", new { ticket = probe });
        reply.EnsureSuccessStatusCode();
        return (await reply.Content.ReadFromJsonAsync<TextOffer>())!.Ticket;
    }
    await Status("no text without a click", SendText(lease.Ticket, "hello"), 409);
    fieldId = null;
    var missed = await LeftClick();
    await Status("non-editable focus opens no keyboard", http.PostAsJsonAsync("text", new { ticket = missed }), 204);
    fieldId = "search";
    string field = await Keyboard();
    fieldId = "other";
    await Status("field changed before send", SendText(field, "no"), 409);
    await Status("reject control characters", SendText(await Keyboard(), "a\nb"), 400);
    await Status("reject oversized text", SendText(await Keyboard(), new string('x', 241)), 400);
    await Status("no raw key or submit field", http.PostAsJsonAsync("text",
        new { ticket = await Keyboard(), text = "abc", submit = true }), 400);
    field = await Keyboard();
    await Status("Unicode text", SendText(field, "hello مرحبا 👋"), 204);
    await Status("never repeat insertion", SendText(field, "again"), 409);
    Check("only one exact insertion", typed.SequenceEqual(["hello مرحبا 👋"]));
    field = await Keyboard();
    await LeftClick();
    await Status("new click invalidates old offer", SendText(field, "late"), 409);
    field = await Keyboard();
    time.Advance(91);
    await Status("expired keyboard", SendText(field, "late"), 409);
    lease = (await http.GetFromJsonAsync<Receipt>("pad"))!;
    field = await Keyboard();
    clients.Allow(otherDigest, Access.Volume);
    clients.Allow(otherDigest, Access.Power);
    await Status("limiting access discards pending text", SendText(field, "late"), 409);
    lease = (await http.GetFromJsonAsync<Receipt>("pad"))!;
    inputs.Clear();
    using var press = await Pad("down", lease);
    press.EnsureSuccessStatusCode();
    await Status("no duplicate pointer press", Pad("down", lease), 409);
    time.Advance(2);
    pad.Expire();
    Check("timeout releases drag", inputs.SequenceEqual(["down","up"]));
    await Status("no input after expiry", Pad("click", (await press.Content.ReadFromJsonAsync<Receipt>())!), 409);
    lease = (await http.GetFromJsonAsync<Receipt>("pad"))!;
    await Status("new drag", Pad("down", lease), 200);
    clients.Revoke(otherDigest);
    Check("revocation releases drag", inputs.SequenceEqual(["down","up","down","up"]));
    await Status("revoked pointer session", http.GetAsync("pad"), 401);
    var positions = new List<int>();
    using var reordered = new Trackpad(time, (action, x, y) => { positions.Add(x); return true; });
    var (_, opening) = reordered.Handle("watch", null, () => true);
    Check("bounded motion pipeline advertised", opening!.MotionWindow == 4);
    int Send(int n) => reordered.Handle("watch", new(opening.Ticket, "move", n, 0, n), () => true).Item1;
    Check("out-of-order moves wait for the gap", Send(4) == 200 && Send(3) == 200 && Send(2) == 200 && positions.Count == 0);
    Check("reject duplicate, oversize window and click past a gap", Send(2) == 409 && Send(5) == 409 &&
        reordered.Handle("watch", new(opening.Ticket, "click"), () => true).Item1 == 409);
    Check("all distance delivered in order", Send(1) == 200 && positions.SequenceEqual([1, 2, 3, 4]));
    Check("old motion cannot replay", Send(1) == 409);
    Check("barrier consumes the old ticket", reordered.Handle("watch", new(opening.Ticket, "click"), () => true).Item1 == 200 && Send(5) == 409);
    var (_, interrupted) = reordered.Handle("watch", null, () => true);
    reordered.Handle("watch", new(interrupted!.Ticket, "move", 9, 0, 2), () => true);
    time.Advance(2);
    Check("missing moves expire without replay", reordered.Handle("watch", new(interrupted.Ticket, "move", 7, 0, 1), () => true).Item1 == 409 &&
        positions.SequenceEqual([1, 2, 3, 4, 0]));
    var traces = new List<(string Action, int X, int Y)>();
    using var smooth = new Trackpad(time, (a,x,y) => { traces.Add((a,x,y)); return true; });
    var ticket = smooth.Handle("watch", null, () => true).Item2!.Ticket;
    int Input(string action, int x = 0, int y = 0, int? seq = null) =>
        smooth.Handle("watch", new(ticket, action, x, y, seq), () => true).Item1;
    Check("first movement frame delivered immediately", Input("move", 38, -20, 1) == 200 &&
        traces.Count == 1 && traces[0].X == 19);
    time.AdvanceMs(16); smooth.Tick();
    time.AdvanceMs(16); smooth.Tick();
    Check("movement split without drift", traces.Count == 3 && traces.Sum(i => i.X) == 38 && traces.Sum(i => i.Y) == -20);
    Input("move", 100, -29, 2);
    Input("move", -39, 11, 3);
    Check("reverse motion then button flushes remaining frames", Input("click") == 200 &&
        traces.Last().Action == "click" && traces.Sum(i => i.X) == 99 && traces.Sum(i => i.Y) == -38);
    ticket = smooth.Handle("watch", null, () => true).Item2!.Ticket;
    Input("move", 14, -9, 1);
    var initial = traces.Count;
    time.AdvanceMs(16); smooth.Tick();
    Check("normal motion finishes in one trailing frame", traces.Count == initial + 1 &&
          traces[^1] == ("move", 7, -5));
    Input("move", 65, 10, 2);
    int beforeClose = traces.Count;
    Input("close");
    time.Advance(1); smooth.Tick();
    Check("close cancels outstanding frames", traces.Count == beforeClose);
    ticket = smooth.Handle("watch", null, () => true).Item2!.Ticket;
    time.Advance(2);
    Check("idle grace allows only keep, never late input", Input("click") == 409 && Input("move", 1, 2, 1) == 409 &&
        Input("keep") == 200 && traces.Count == beforeClose);
    ticket = smooth.Handle("watch", null, () => true).Item2!.Ticket;
    time.Advance(4);
    Check("idle session expires", Input("keep") == 409);
    var held = new List<string>();
    using var exiting = new Trackpad(time, (action, _, _) => { held.Add(action); return true; });
    var (_, session) = exiting.Handle("watch", null, () => true);
    exiting.Handle("watch", new(session!.Ticket, "down"), () => true);
    exiting.Dispose();
    exiting.Dispose();
    Check("exit releases drag synchronously and only once", held.SequenceEqual(["down", "up"]));
    Check("closed trackpad refuses input", exiting.Handle("watch", null, () => true).Item1 == 403);
    Console.WriteLine($"{passed} Watch checks passed. Real loopback HTTPS, simulated Windows output.");
}
finally { await host.StopAsync(); }

sealed class Clock : TimeProvider
{
    private long _now;
    public override long GetTimestamp() => _now;
    public void AdvanceMs(int milliseconds) => _now += milliseconds * TimestampFrequency / 1000;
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

sealed class FakePanel(FakeOutput output) : IPanelSource
{
    public string Display = "main";
    public int Value = 40;
    public int Changes;
    public string? Focus = "video";
    public int Player = 50;
    public int Theme;
    public Task<Panel> Read(string page) => Task.FromResult(page == "settings" ?
        new Panel([new("theme", "Theme", null, Theme, 0, 1, "main")],
            Options: new() { ["theme"] = ["Ocean", "Light"] }) : page == "display" ?
        new Panel([new Choice("brightness","Brightness", null, Value, 0, 100, Display),
            new Choice("display.1", "Second", Display == "other", Target:"other")], "Test screen",
            Iqama: new(true, [new("Fajr", 1800000000)])) :
        new Panel([new Choice("cycle","Switch output", Binding: output.State.Id), .. VideoPlayer.Choices(Focus)]));
    public Task<bool> Apply(Choice item, int? value, Func<bool> current)
    {
        if (!current()) return Task.FromResult(false);
        if (item.Id == "theme") { Theme = value!.Value; return Task.FromResult(true); }
        if (item.Id is "videoUp" or "videoDown")
            return Task.FromResult(VideoPlayer.Apply(item, Focus, current, up => { Player += up ? 5 : -5; return true; }));
        if (item.Id == "cycle")
        {
            var previous = output.State;
            AudioCycle.TrySwitchNext([1, 2], previous.Id == "A" ? 1 : 2, previous.Id,
                slot => [slot == 1 ? "A" : "B"], id =>
                {
                    output.State = new(id, "Other", 9, false, previous.Generation + 1);
                    return true;
                });
        }
        if (item.Id == "display.1") Display = item.Target!;
        if (value != null) Value = value.Value;
        Changes++;
        return Task.FromResult(true);
    }
}

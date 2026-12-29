using System.Drawing;
using PCCompanion;
using static PCCompanion.MoveAllPlan;

int passed = 0;
void Check(string name, bool condition)
{
    if (!condition) throw new Exception($"FAIL {name}");
    Console.WriteLine($"PASS {name}");
    passed++;
}

var browser = new AppWindow(1, 101, 201, @"C:\Browser\browser.exe");
var notes = new AppWindow(2, 102, 202, @"C:\Tools\notes.exe");
var player = new AppWindow(3, 103, 203, @"C:\Tools\player.exe");
var explorer = new AppWindow(4, 104, 204, @"C:\Windows\explorer.exe");
var original = new Rectangle(50, 70, 1300, 720);
var primary = new Rectangle(0, 0, 1920, 1080);
var secondary = new Rectangle(-1200, -90, 1200, 800);

var secondBrowser = browser with { Handle = 5 };
var desktop = Create([new(browser, false, false), new(secondBrowser, false, false),
    new(explorer, false, false)], new Dictionary<AppWindow, Rectangle>());
Check("moves every eligible window including browsers sharing a process and Explorer",
    desktop.Windows.SequenceEqual([browser, secondBrowser, explorer]));
Check("Steam library path is case insensitive", LooksLikeGame(@"D:\steam\SteamApps\Common\Game\example.exe", "unknown"));
Check("protects a windowed Xbox game", LooksLikeGame(@"C:\XboxGames\Title\Content\play.exe", "unknown"));
Check("recognizes Unity and Unreal outside known libraries",
    LooksLikeGame(@"C:\custom\game.exe", "UnityWndClass") && LooksLikeGame(@"D:\test\app.exe", "UnrealWindow"));
Check("regular browser remains eligible", !LooksLikeGame(browser.Executable, "Chrome_WidgetWin_1"));
Check("protects borderless fullscreen on negative-coordinate monitor", IsFullScreen(secondary, secondary, false, false));
Check("maximized desktop app is still eligible", !IsFullScreen(new(-8, -8, 1936, 1096), primary, true, false));
Check("maximized frameless desktop app on an auto-hiding taskbar is eligible",
    !IsFullScreen(primary, primary, true, false));
Check("captioned window fit to a smaller monitor can return", !IsFullScreen(secondary, secondary, false, true));
Check("bounds shrink and clamp to a smaller monitor", FitOnDisplay(original, primary, secondary) == new Rectangle(-1200, -20, 1200, 720));
Check("moved window fits after a work area change",
    FitOnDisplay(new(-50, -80, 1920, 1080), primary, primary with { Y = 40, Height = 1040 }) == new Rectangle(0, 40, 1920, 1040));

var batch = Create([new(browser, false, true), new(notes, false, false), new(player, false, false),
    new(explorer, true, false)], new Dictionary<AppWindow, Rectangle>());
Check("outgoing batch omits protected and secondary windows",
    !batch.BringBack && batch.Windows.SequenceEqual([notes, player]) && batch.ProtectedCount == 1);
batch.RecordSuccess(notes, original);
Check("only confirmed moves receive return positions", batch.ReturnPositions.Count == 1 && batch.ReturnPositions[notes] == original);

var back = Create([new(notes, true, false), new(player, false, false), new(explorer, true, false)], batch.ReturnPositions);
Check("return targets only our moved window", back.BringBack && back.Windows.SequenceEqual([notes]));
back.RecordSuccess(notes, default);
Check("successful return ends the cycle", back.ReturnPositions.Count == 0);
var reused = notes with { ProcessId = 555 };
var stale = Create([new(reused, true, false), new(player, false, false)], batch.ReturnPositions);
Check("reused window handle cannot inherit a return position", !stale.BringBack && stale.ReturnPositions.Count == 0);
var manual = Create([new(notes, false, false)], batch.ReturnPositions);
Check("manual return clears pending status", !manual.BringBack && manual.ReturnPositions.Count == 0);
var blocked = Create([new(notes, true, true)], batch.ReturnPositions);
Check("protected return never moves a protected window", blocked.Windows.Count == 0 && blocked.ProtectedCount == 1);
var next = Create([new(notes, true, true), new(player, false, false)], blocked.ReturnPositions);
Check("protected return cannot trap the button", !next.BringBack && next.Windows.SequenceEqual([player]));
next.RecordSuccess(player, new(23, 40, 1000, 500));
var resumed = Create([new(notes, true, false), new(player, true, false)], next.ReturnPositions);
Check("return includes prior protected app once idle", resumed.BringBack && resumed.Windows.SequenceEqual([notes, player]));
Console.WriteLine($"{passed} Move All Apps checks passed.");

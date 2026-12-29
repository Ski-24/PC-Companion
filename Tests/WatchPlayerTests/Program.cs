using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using PCCompanion.Watch;

// Disposable CI desktop only. The page moves focus itself. No input injection,
// remote debugging, network video, or user Chrome profile is used.
if (Environment.GetEnvironmentVariable("PC_COMPANION_CHROME_SMOKE") != "1")
{
    Console.WriteLine("Windowed Chrome check runs on the Windows installer runner.");
    return;
}

string chrome = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
    .Select(folder => Path.Combine(Environment.GetFolderPath(folder), @"Google\Chrome\Application\chrome.exe"))
    .First(File.Exists);
var work = Directory.CreateTempSubdirectory("companion-test-").FullName;
var file = Path.Combine(work, "player.html");
File.WriteAllText(file, """
    <!doctype html><title>Windowed player test</title>
    <input id="search" placeholder="Search">
    <div id="movie_player" class="html5-video-player playing-mode" tabindex="0"
         role="application" aria-label="Test player" style="width:480px;height:270px;background:#eee">
        <div tabindex="0" id="surface" role="group" aria-label="Video surface">Video</div>
        <div tabindex="0" id="slider" role="slider" aria-label="Seek" aria-valuenow="20" class="ytp-progress-bar">20</div>
        <input id="editor" placeholder="Editor">
    </div>
    <div tabindex="0" id="outside" role="group" aria-label="Page">Page</div>
    <script>
    const ids = ['movie_player','surface','slider','search','editor','outside'];
    let index = 0;
    setInterval(() => document.getElementById(ids[index++ % ids.length]).focus(), 750);
    </script>
    """);
var start = new ProcessStartInfo(chrome) { UseShellExecute = false };
foreach (var flag in new[] { "--user-data-dir=" + Path.Combine(work, "profile"), "--no-first-run",
    "--no-default-browser-check", "--disable-background-networking", "--disable-sync", "--new-window",
    "--force-renderer-accessibility", "--window-size=870,650", new Uri(file).AbsoluteUri })
    start.ArgumentList.Add(flag);

using var browser = Process.Start(start) ?? throw new Exception("Chrome did not start.");
try
{
    var pending = new HashSet<string> { "movie_player", "surface", "slider", "search", "editor", "outside" };
    var timer = Stopwatch.StartNew();
    string? playerId = null;
    string? previous = null;
    bool traced = false;
    while (timer.Elapsed < TimeSpan.FromSeconds(30) && pending.Count > 0)
    {
        Thread.Sleep(90);
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) continue;
            string id = focused.Current.AutomationId;
            if (!pending.Contains(id))
            {
                if (previous != id) Console.WriteLine($"Waiting on windowed fixture, focus type {focused.Current.ControlType.ProgrammaticName}");
                previous = id;
                continue;
            }
            if (previous != id) Console.WriteLine($"Testing focus on {id} ({focused.Current.ControlType.ProgrammaticName})");
            previous = id;
            var match = BrowserFocus.Capture();
            if (AutomationElement.FocusedElement?.Current.AutomationId != id) continue;
            if (id is "movie_player" or "surface" or "slider")
            {
                if (match == null)
                {
                    if (!traced)
                    {
                        traced = true;
                        var node = focused;
                        for (int i = 0; i < 24 && node != null; i++, node = TreeWalker.RawViewWalker.GetParent(node))
                        {
                            var n = node.Current;
                            bool url = n.ControlType == ControlType.Document &&
                                node.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) is string value &&
                                value.Contains("player.html");
                            Console.WriteLine($"{n.ControlType.ProgrammaticName} root={n.AutomationId == "movie_player"} visible={!n.IsOffscreen} handle={n.NativeWindowHandle != 0} url={url}");
                        }
                    }
                    continue;
                }
                if (Path.GetFileName(new Uri(match.Document).LocalPath) != "player.html" || VideoPlayer.IsVideo(match.Document))
                    throw new Exception("Unexpected document binding or local page authorized");
                playerId ??= match.PlayerId;
                if (playerId != match.PlayerId) throw new Exception("Player identity changed between children");
            }
            else if (match != null) throw new Exception($"Unrelated focus accepted on {id}");
            Console.WriteLine($"PASS windowed Chrome focus on {id}");
            pending.Remove(id);
        }
        catch (ElementNotAvailableException) { }
    }
    if (pending.Count > 0) throw new Exception($"Missing Chrome focus checks: {string.Join(", ", pending)}");
}
finally
{
    if (!browser.HasExited)
    {
        browser.CloseMainWindow();
        if (!browser.WaitForExit(3000)) browser.Kill(entireProcessTree: true);
    }
}

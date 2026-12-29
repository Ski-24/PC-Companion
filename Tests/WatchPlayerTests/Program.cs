using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Builder;
using System.Net;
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
    <input id="search" type="search" placeholder="Search">
    <form role="search" autocomplete="off">
        <input id="query" type="text" name="search_query" role="combobox" aria-label="Search"
               aria-autocomplete="list" aria-controls="results" aria-expanded="false" autocomplete="off">
        <div id="results" role="listbox" hidden></div>
    </form>
    <input id="secret" type="password">
    <input id="fixed" readonly>
    <div id="movie_player" class="html5-video-player playing-mode" tabindex="0"
         role="application" aria-label="Test player" style="width:480px;height:270px;background:#eee">
        <div tabindex="0" id="surface" role="group" aria-label="Video surface">Video</div>
        <div tabindex="0" id="slider" role="slider" aria-label="Seek" aria-valuenow="20" class="ytp-progress-bar">20</div>
        <input id="editor" placeholder="Editor">
    </div>
    <div tabindex="0" id="outside" role="group" aria-label="Page">Page</div>
    <script>
    const ids = ['movie_player','surface','slider','search','query','secret','fixed','editor','outside'];
    let index = 0;
    setInterval(() => document.getElementById(ids[index++ % ids.length]).focus(), 750);
    </script>
    """);
// Serve only the test page over loopback. The production field selector
// excludes file pages and browser chrome.
using var site = new WebHostBuilder().UseKestrel(o => o.Listen(IPAddress.Loopback, 0))
    .Configure(app => app.Run(async context =>
    {
        if (context.Request.Path != "/player.html") { context.Response.StatusCode = 404; return; }
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(File.ReadAllText(file));
    })).Build();
site.Start();
var address = site.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.Single() + "/player.html";
var start = new ProcessStartInfo(chrome) { UseShellExecute = false };
foreach (var flag in new[] { "--user-data-dir=" + Path.Combine(work, "profile"), "--no-first-run",
    "--no-default-browser-check", "--disable-background-networking", "--disable-sync", "--new-window",
    "--window-size=870,650", address })
    start.ArgumentList.Add(flag);

using var browser = Process.Start(start) ?? throw new Exception("Chrome did not start.");
try
{
    var pending = new HashSet<string> { "movie_player", "surface", "slider", "search", "query", "secret", "fixed", "editor", "outside" };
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
            if (id is "search" or "query" or "editor" or "fixed" or "secret")
            {
                var bounds = focused.Current.BoundingRectangle;
                var point = ((int)(bounds.X + bounds.Width / 2), (int)(bounds.Y + bounds.Height / 2));
                var target = TextFocus.Capture(point);
                if (AutomationElement.FocusedElement?.Current.AutomationId != id) continue;
                if (id is "secret" or "fixed")
                {
                    if (target != null) throw new Exception($"Unsafe field accepted on {id}");
                }
                else
                {
                    if (target == null)
                    {
                        Console.WriteLine($"No text target for {id}, type {focused.Current.ControlType.ProgrammaticName}, framework {focused.Current.FrameworkId}, explicit password property {focused.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false}");
                        continue;
                    }
                    if (id == "query")
                    {
                        Console.WriteLine($"Autocomplete text pattern {focused.TryGetCurrentPattern(TextPattern.Pattern, out _)}");
                        var entry = new TextEntry(TimeProvider.System, () => point, TextFocus.Capture);
                        var probe = entry.Click("test")!;
                        var (_, offer) = entry.Handle("test", new TextRequest(probe), () => true).GetAwaiter().GetResult();
                        if (offer == null || AutomationElement.FocusedElement?.Current.AutomationId != id) continue;
                        var (code, _) = entry.Handle("test", new TextRequest(offer.Ticket, "hello مرحبا"), () => true).GetAwaiter().GetResult();
                        if (code != 204) continue;
                        Thread.Sleep(60);
                        if (focused.GetCurrentPropertyValue(ValuePattern.ValueProperty) as string != "hello مرحبا")
                            throw new Exception("Autocomplete value not applied");
                        Console.WriteLine("PASS browser autocomplete probe and insert");
                        pending.Remove(id);
                        continue;
                    }
                    if (TextFocus.Capture((-10000, -10000)) != null) throw new Exception("Unrelated click accepted");
                    if (AutomationElement.FocusedElement?.Current.AutomationId != id) continue;
                    string sample = "Remote مرحبا " + id;
                    if (!target.Insert(sample, () => AutomationElement.FocusedElement?.Current.AutomationId == id)) continue;
                    Thread.Sleep(55);
                    if (focused.GetCurrentPropertyValue(ValuePattern.ValueProperty) as string != sample)
                        throw new Exception($"Failed Unicode insertion on {id}");
                    Console.WriteLine($"PASS Unicode text in {id}");
                }
            }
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

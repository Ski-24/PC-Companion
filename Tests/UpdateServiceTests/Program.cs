using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using static PCCompanion.UpdateService;

byte[] payload = new byte[165000];
new Random(57).NextBytes(payload);
var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
var asset = new
{
    name = "PCCompanion-Setup-1.0.34.exe",
    browser_download_url = "https://github.com/Ski-24/PC-Companion/releases/download/v1.0.34/PCCompanion-Setup-1.0.34.exe",
    size = payload.Length,
    digest = "sha256:" + sha
};
var helper = asset with { name = "helper.exe" };
CheckResult Parse(object candidate, string tag = "v1.0.34") =>
    ParseRelease(JsonSerializer.SerializeToElement(new { tag_name = tag, assets = new[] { helper, candidate } }),
        new Version(1, 0, 33));

var release = Parse(asset);
Check(release.Status == Status.UpdateAvailable && release.Info?.AssetName == asset.name, "finds the installer after an unrelated EXE");
Check(Parse(asset, "v1.0.33").Status == Status.UpToDate, "same release needs no update");
Check(Parse(asset, "v1.0.30").Status == Status.UpToDate, "never downgrades");
Check(Parse(asset, "v1.0.34-rc").Status == Status.Failed, "rejects a tag suffix");
Check(Parse(asset with { name = "../setup.exe" }).Status == Status.Failed, "rejects an unexpected path");
Check(Parse(asset with { browser_download_url = "https://example.com/installer.exe" }).Status == Status.Failed, "requires repository URL");
Check(Parse(asset with { size = 0 }).Status == Status.Failed, "requires a published size");
Check(Parse(asset with { digest = "" }).Status == Status.Failed, "requires a checksum");
Check(Parse(asset with { digest = "sha256:" + new string('z',64) }).Status == Status.Failed, "requires hex checksum");

async Task<bool> Verify(byte[] bytes, CancellationToken ct = default)
{
    using var src = new MemoryStream(bytes);
    using var dst = new MemoryStream();
    try { await CopyVerifiedAsync(src, dst, release.Info!, null, ct); }
    catch (InvalidDataException) { return false; }
    return dst.ToArray().SequenceEqual(payload);
}
Check(await Verify(payload), "accepts complete multi-buffer download");
Check(!await Verify(payload[..^1]), "rejects truncated download");
Check(!await Verify([..payload, 0]), "rejects oversized download");
var changed = payload.ToArray();
changed[0] ^= 1;
Check(!await Verify(changed), "rejects different bytes with the same length");
try { await Verify(payload, new CancellationToken(true)); throw new Exception("Expected cancellation"); }
catch (OperationCanceledException) { Check(true, "cancellation aborts download"); }

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine($"PASS {message}");
}

// Suppress production logging in this offline test.
static class Logger { public static void Log(string message) { } }

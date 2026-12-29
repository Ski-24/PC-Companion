# Watch remote engineering notes

## Existing control paths

- Key — `StreamDeckPlugin/src/plugin.ts` registers `SwitchAudio` from `actions.ts`. `CommandAction.onKeyDown` starts the EXE with `--switch-audio`. A second instance in `App.xaml.cs` uses `ParseCommand` and `SendCommand` over current-user-only `PCCompanion_CmdPipe`. The owner dispatches to `PopupWindow.HandleCommand`, then `DoSwitchAudio`, the same method used by the tray. `AudioManager.SwitchToNext` uses `AudioCycle` candidate selection, Windows policy and default verification. `RefreshState` → `WriteStatusJson` writes the audio label and slot. The plugin watches and polls that file.
- Dial — `DialBrightness` uses `BrightnessDialAction.onDialRotate` and the HDR and brightness fields. It coalesces absolute `--set-brightness=<value>|<displayId>` launches through the same pipe. The popup checks the display, queues `ApplyBrightnessValue`, calls `BrightnessService.Set` on a worker and updates `displayBrightness` through `WriteSliderStatusJson`. The dial listens for updates.
- Watch — only the owning tray creates `WatchRemote`. When enabled, NAudio default-output callbacks invalidate old grants and refresh existing tray/key feedback. The Watch reads current master level and mute directly through the same NAudio 2.2.1 multimedia render endpoint. The existing key and tray show the output, with no new volume UI on either. No command, pipe, plugin, installer, version or updater changes are needed.

## Wire and trust

The Watch uses foreground [URLSession HTTPS per TN3135](https://developer.apple.com/documentation/technotes/tn3135-low-level-networking-on-watchos), ephemeral sessions, no redirects, and a 1.5 s active refresh. Manual canonical RFC 1918 IPv4 only. The tray selects one Windows Private adapter/profile, rechecks it every 3 s, fails closed on stale verification and checks each peer against its subnet. [Kestrel](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-8.0) runs inside the process using the .NET 8 ASP.NET Core framework reference. No extra Windows service. The existing self-contained deployment includes the framework.

1. The first URLSession challenge **always cancels**. Compare the first 24 uppercase hex characters of SHA-256 over the PC's [PKCS #1 public key](https://developer.apple.com/documentation/security/seckeycopyexternalrepresentation(_:_:)) on both screens. After manual verification the full 256-bit pin must match. [Server trust evaluation](https://developer.apple.com/documentation/foundation/performing-manual-server-trust-authentication) anchors only that matching leaf, checks dates and the stable TLS service name `pc-companion.local`, and requires TLS 1.2 or newer. This name is never browsed or resolved. Renewed 90-day leaves retain the key. The early five-year certificate failed Apple's validity check. Schannel uses a user key container to avoid [ephemeral-key handshake failures](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-troubleshooting).
2. The Watch generates a random 32-byte token represented as uppercase hex. `POST /v1/pair` sends only the uppercase SHA-256 digest of the ASCII token. One pending request in a two-minute PC-opened window. Compare the first eight digest characters before local approval. The Watch polls audio for approval. The PC keeps digests and its RSA private key in a [current-user DPAPI](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata) file. The Watch keeps the token, pin and address in unlocked, device-only Keychain storage. Neither bearer token nor key belongs in logs or examples.
3. See [the shared fixtures](watch-v1.json). Send JSON, up to 2048 bytes. GET returns the active endpoint and current state. A write must use the latest ticket for this credential and output within six seconds. The server serializes, rechecks authorization, validates the endpoint generation and observed state, and sets only that captured device. A successful write invalidates outstanding grants and returns actual readback. No automatic mutation retries. Restart loses all grants. HTTP 202 means pending, 400 malformed, 401 unpaired/revoked, 403 pairing closed or network denied, 409 stale, 503 unavailable. The Watch drops pending changes on conflict, loss of focus or disconnect.

## Orbit review

Inspected [8be9d105f163b1264ac11e28de84f81d81c0f786](https://github.com/AceDimi2005/Orbit/tree/8be9d105f163b1264ac11e28de84f81d81c0f786), including [LICENSE](https://github.com/AceDimi2005/Orbit/blob/8be9d105f163b1264ac11e28de84f81d81c0f786/LICENSE) and [THIRD_PARTY_NOTICES.md](https://github.com/AceDimi2005/Orbit/blob/8be9d105f163b1264ac11e28de84f81d81c0f786/THIRD_PARTY_NOTICES.md). The distribution is GPLv3 with an App Store exception and describes MIT availability for original files. These five files are in Orbit's own source and test folders with no separate attribution headers. No upstream code or assets imported or adapted. Scenarios were independently implemented against this protocol. No Orbit dependencies or additional redistribution notices.

| File under Orbit-iOS | Imports and decision |
|---|---|
| Orbit/VolumeCommandQueue.swift | Foundation. Scalar-only, no endpoint binding. The upstream test passed. An extra probe enqueued 20 on A, queued 24 during the send, then changed the live target to B before flush. It delivered A20 then B24. Cancel is caller-driven. Use our own ticket-bound worker. |
| Tests/VolumeCommandQueueTests.swift | Foundation. Cover burst replacement, bounds, cancellation and serialization in XCTest, adding reversals and state conflicts. |
| Shared/OrbitWatchHTTPClient.swift | Foundation, CryptoKit, Security. Retain the ideas of immutable targets, pin checks and redirect rejection. Independent enrollment and request types. |
| Shared/OrbitCursorPipeline.swift | Foundation. Reviewed additive motion and ordered control events. Our queue sums adjacent deltas, splits bounded requests and uses single-use HTTPS receipts and host-side drag expiry. |
| Tests/OrbitCursorPipelineTests.swift | Foundation. Re-created the motion-total, ordering, interruption and bounded queue cases in Swift. Added host-side duplicate, timeout, revocation and disposal tests. |

## Reproduce on this Mac

macOS 26.6.2 arm64, Xcode 27.3 (27C47), Swift 6.4.4, watchOS SDK and runtime 27.3, Node 26.12.1. PowerShell and dotnet were absent from PATH. Installed Microsoft's SDK 8.0.428 into temporary storage for this run. Use an installed .NET 8 SDK if the temporary directory is gone. Run from the repo root.

```bash
sw_vers
xcodebuild -version
xcodebuild -showsdks
xcrun simctl list devices available
xcrun devicectl list devices
security find-identity -p codesigning -v
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [ -x /tmp/pcc-watch/dotnet/dotnet ]; then
  export DOTNET_ROOT=/tmp/pcc-watch/dotnet
  export PATH="$DOTNET_ROOT:$PATH"
fi
for t in AudioCycle MoveAll PrayerAlarm Settings WatchRemote; do
  dotnet run --project Tests/${t}Tests -c Release || exit 1
done
dotnet build Tests/UpdateServiceTests -c Release -p:EnableWindowsTargeting=true
dotnet exec --runtimeconfig Tests/AudioCycleTests/bin/Release/net8.0/AudioCycleTests.runtimeconfig.json Tests/UpdateServiceTests/bin/Release/net8.0-windows/UpdateServiceTests.dll
dotnet build Tests/UpdatePopupTests -c Release -p:EnableWindowsTargeting=true
dotnet build App/PCCompanion -c Debug -r win-x64 -p:EnableWindowsTargeting=true
dotnet build App/PCCompanion -c Release -r win-x64 -p:EnableWindowsTargeting=true --self-contained
(cd StreamDeckPlugin && npm ci --no-audit --no-fund && npm run build)
Watch/test-https.sh
```

Baseline passed 17 audio, 22 window, 14 prayer and 11 settings cases. Final settings passed 15, other counts unchanged. New host passed 50. Direct updater run required WindowsDesktop (NETSDK1100 before enabling targeting). Its 14 offline cases passed with the portable runtime configuration above. UpdatePopup only cross-built. Both Windows app configurations built with zero warnings and errors. Plugin built with existing Zod Rollup warnings. The shell harness runs nine Swift cases plus one pinned loopback integration case against temporary fake audio. All ten passed. Standalone `swift test --package-path Watch` skips interop without the harness.

```bash
id=00455246-5508-41D7-AED3-B6A74A17DF62
dd=/tmp/pcc-watch/Derived
project=Watch/PCCompanion.xcodeproj
xcodebuild -project "$project" -scheme PCCompanion -derivedDataPath "$dd" -showdestinations
xcodebuild -project "$project" -scheme PCCompanion -derivedDataPath "$dd" -configuration Debug -destination "platform=watchOS Simulator,id=$id" build
xcodebuild -project "$project" -scheme PCCompanion -derivedDataPath "$dd" -configuration Release -destination 'generic/platform=watchOS' CODE_SIGNING_ALLOWED=NO build
# If shut down, first run xcrun simctl boot "$id"
xcrun simctl install "$id" "$dd/Build/Products/Debug-watchsimulator/PCCompanion.app"
xcrun simctl launch --terminate-running-process "$id" com.ski24.pccompanion.watchkitapp --fake-pc
# After the main screen appears
xcrun simctl io "$id" screenshot "/tmp/pcc-watch/$id.png"
```

Both builds passed with App Intents metadata skipped. Also installed and launched on `D0637068-DA6C-4FD0-9AD5-5220796C7095`. On the 46 mm simulation tapped Mute and scrolled the Crown in Device Hub. Readback changed from 42 to 40 and stayed muted. Tap Simulated PC for swap and interruption controls. The fake requires a Debug simulator launch argument and is absent from the device binary. At the time of the simulator checks no physical device was listed. See [handoff](APPLE_WATCH_HANDOFF.md) for remaining checks.

## Follow-up with Xcode signed in

Xcode found one paid team on this Mac. The ignored `Watch/Local.xcconfig` sets `DEVELOPMENT_TEAM[sdk=watchos*]` locally. The simulator still builds without a team. These commands produced development-signed Debug and Release builds. Both passed strict signature verification. The embedded profiles covered the application identifier and matched the signing team. Neither build was distributed.

```bash
for config in Debug Release; do
  xcodebuild -project Watch/PCCompanion.xcodeproj -scheme PCCompanion \
    -derivedDataPath /tmp/pcc-watch/Signed -configuration "$config" \
    -destination 'generic/platform=watchOS' -allowProvisioningUpdates build
  codesign --verify --deep --strict --verbose=2 "/tmp/pcc-watch/Signed/Build/Products/$config-watchos/PCCompanion.app"
done
xcrun devicectl list devices --hide-headers --hide-default-columns --columns State Model Fidelity
Watch/test-https.sh --simulator D0637068-DA6C-4FD0-9AD5-5220796C7095
```

The original ten tests also passed in a temporary SwiftPM watchOS simulator run. An extra unhosted Keychain probe returned OSStatus -34018 (missing app entitlement). The simulator command above runs a disposable app with its own identifier, using the production Keychain and HTTPS code. It verifies the fake server pin, enrolls once, writes 39% and mute, launches a second process, restores the pairing and writes 38% and unmute. Both confirmations passed. This tests simulator app storage and loopback HTTPS only. The booted simulator ID may differ on another Mac.

## Physical Watch installation

On 2026-12-29 Device Hub rejected a setup code and then reported a cancellation. A fresh wireless pairing succeeded. Xcode reported watchOS 27.0, paired, connected and Developer Mode enabled. The generic build's profile did not cover the newly paired Watch. Built from `12c010a` with automatic device registration and checked that the new development profile covered the Watch. The profile expires 2027-12-29. No personal device identifiers or signing materials are needed in the repository.

For a repeat deployment, set `WATCH_UDID` to the physical watchOS destination ID and `WATCH_ID` to the same Watch's CoreDevice identifier from the two listing commands. Only register a Watch you own on the selected team.

```bash
xcodebuild -project Watch/PCCompanion.xcodeproj -scheme PCCompanion -derivedDataPath /tmp/pcc-watch/Signed -showdestinations
xcrun devicectl list devices --json-output -
app=/tmp/pcc-watch/Signed/Build/Products/Release-watchos/PCCompanion.app
xcodebuild -project Watch/PCCompanion.xcodeproj -scheme PCCompanion -derivedDataPath /tmp/pcc-watch/Signed \
  -configuration Release -destination "platform=watchOS,id=${WATCH_UDID:?}" \
  -allowProvisioningUpdates -allowProvisioningDeviceRegistration build
codesign --verify --deep --strict --verbose=2 "$app"
xcrun devicectl device install app --device "${WATCH_ID:?}" "$app" --timeout 90
xcrun devicectl device process launch --device "$WATCH_ID" com.ski24.pccompanion.watchkitapp --timeout 30
xcrun devicectl device info processes --device "$WATCH_ID" --search PCCompanion --timeout 25
xcrun devicectl device info apps --device "$WATCH_ID" --bundle-id com.ski24.pccompanion.watchkitapp --timeout 25
```

Build and signature checks passed. Xcode warned about missing precompiled module caches after temporary disk cleanup and skipped unused App Intents metadata. Installation and launch succeeded without a simulator flag. CoreDevice confirmed PC Companion 1.0 (1) and a running process. See the [handoff](APPLE_WATCH_HANDOFF.md) for the latest hardware results. The temporary .NET SDK was removed to free disk space. To repeat the host checks with an installed .NET 8 SDK, skip the temporary DOTNET_ROOT and PATH overrides.

## USB test build for Windows x64

Built the tray from a clean checkout of `a1378b6240467ed094ab7c2b036c0a83b432d737` with the repo's standalone Release flags and Windows targeting on macOS. The destination is a new local folder. No installer, signing service, release or upload is involved. Keep the EXE and all six native DLLs together, omit the debug PDB as the installer does, and include the repo license.

```bash
dotnet publish App/PCCompanion/PCCompanion.csproj -r win-x64 -c Release --self-contained \
  -p:PublishSingleFile=true -p:EnableWindowsTargeting=true -o "$STAGE/Windows-x64"
file "$STAGE/Windows-x64/PCCompanion.exe"
shasum -a 256 "$STAGE/Windows-x64/PCCompanion.exe"
```

Set `STAGE` to a fresh absolute staging directory before running these commands. This copy's EXE SHA-256 is `ac32e8b5b6268bd9af0fe2110fba3425eaea8d08a21c2e0ca296e3bc17dacbd2`. Rebuilding can change the hash. The published runtime configuration includes .NET, Windows Desktop and ASP.NET Core 8.0.34. All seven binaries have x86-64 PE headers. The owner subsequently launched this build on Windows.

Re-ran the Mac tests above with temporary .NET 8.0.428. Debug cross-build and local Release packaging succeeded. The previous 50 host checks passed before changes. A new simulated default-output switch away and back during write confirmation initially returned HTTP 200. The server now requires the same output generation on readback, returns 409 and invalidates the ticket. Final results were 55 host checks, 10 Swift tests including real loopback HTTPS, 68 existing regression cases and 14 offline updater tests passed. UpdatePopup cross-built only. The Watch binary and protocol are unchanged.

## Windows network follow-up

On the original USB build the user reported that Enable remote was disabled while the home network was Public. The user subsequently confirmed that the physical Watch connected to the PC and that the Crown volume and mute state matched Windows Sound. The user did not supply numeric before and after values. The Mac follow-up at `b8a3b92` distinguishes a Public profile, a missing usable IPv4 address and a Windows query failure. It still requires a single matching Private profile. The USB was disconnected during this build. Keep the working build for the hardware checks.

Re-ran `dotnet run --project Tests/WatchRemoteTests -c Release` (55 before changes, 65 after, including ten simulated adapter/profile checks) and `Watch/test-https.sh` (10 passed). The Debug build above and the same standalone Release command with `-o publish/Watch-M1-b8a3b92/Windows-x64` succeeded. Windows profile enumeration and the new messages require a real Windows test. If needed, transfer the entire new Windows-x64 folder to a fresh location, exit the previous tray and run the new EXE. Any scoped firewall rule must target the new executable.

## Watch 1.1 controls and trackpad

The owner verified physical volume, mute, output tracking and restart recovery before expanding the feature. The new build uses the same paired HTTPS session and listener. No new pipe commands or background activity. Existing pairings default to volume and mute. Per-Watch controls and optional shutdown permissions are stored with the DPAPI-protected identity. The private app binding for an action never goes on the wire.

- See [shared JSON examples](watch-v1.json). Authenticated `GET /v1/controls`, `/v1/display` and `/v1/windows` issue a single-use six-second ticket and choices for the active page. Submit `POST /v1/control` with `ticket`, `id`, the offered `target` if present and an absolute integer `value` for sliders. Omit unused fields. The response is the refreshed panel. SDR uses tenths. The server checks the selected target, original choice, availability and authorization again. A conflict discards the gesture. Refresh state before another action. The client does not automatically retry actions.
- `cycle` calls the same `DoSwitchAudio` and `AudioCycle` as the tray. The adapter uses current [Windows media sessions](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager?view=winrt-26100) and [supported controls](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionplaybackcontrols?view=winrt-26100). The app retains .NET 8, with Windows SDK 19041 projection and a Windows 10 1809 platform floor. Display operations reuse the popup's selection, brightness and SDR queues, dim gating and HDR controls. Controller, prayer state and moves use the same tray services.
- `GET /v1/pad` starts an exclusive pointer session. `POST /v1/pad` takes `ticket`, `action` and relative `x` and `y` bounded to ±2048. Actions are `move`, `scroll`, `click`, `right`, `down`, `up`, `keep` and `close`. Each receipt replaces the ticket. Close returns 204. The client combines adjacent deltas and preserves order across clicks. While visible only, a 350 ms heartbeat keeps the lease alive. The host releases a drag after 1.2 s inactivity, checked every 100 ms, on revocation or at shutdown. [SendInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) may be blocked on elevated windows or secure desktops.
- `POST /v1/power` is separately authorized. After a two-second hold, `prepare` consumes the controls ticket for a new confirmation ticket. A separate tap sends `confirm`. Dismissal or focus loss before confirmation cancels on the Watch and attempts `cancel`. The Watch clears the prompt after five seconds and the PC expires the ticket at six. A busy host refuses confirmation. One accepted request can initiate one normal shutdown. The fixed Windows invocation uses [zero timeout and no force flag](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown). All power tests used a fake. Never exercise this against a live PC during development.

### Mac checks for 1.1

At `12ba5a2` the host had 65 passing checks. Final source used the same Mac and Xcode as above. Temporary SDK 8.0.428 was at `/tmp/pcc-watch/Controls.J03vnf/sdk`. With `STAGE=/tmp/pcc-watch/Controls.J03vnf`, `DOTNET_ROOT="$STAGE/sdk"` and the SDK on PATH, the portable commands under **Reproduce on this Mac** were rerun, using the existing plugin dependencies and `npm run build`. Results were 101 host checks, 17 audio, 22 window, 14 prayer, 15 settings, 14 offline updater checks and 16 Swift tests, all passing. WPF UpdatePopup only cross-built. The plugin built with existing circular dependency warnings. Swift ↔ Kestrel exercised a wrong pin, pairing, stale volume, display write, switching to a second simulated output at 9%, canceled fake power and pointer motion.

```bash
dotnet build App/PCCompanion -c Debug -r win-x64 -p:EnableWindowsTargeting=true
dotnet publish App/PCCompanion/PCCompanion.csproj -r win-x64 -c Release --self-contained \
  -p:PublishSingleFile=true -p:EnableWindowsTargeting=true -o "$PWD/publish/PC-Companion-Watch-1.1/Windows-x64"
project=Watch/PCCompanion.xcodeproj
id=00455246-5508-41D7-AED3-B6A74A17DF62
xcodebuild -project "$project" -scheme PCCompanion -derivedDataPath "$STAGE/sim" \
  -configuration Debug -destination "platform=watchOS Simulator,id=$id" build
xcrun simctl install "$id" "$STAGE/sim/Build/Products/Debug-watchsimulator/PCCompanion.app"
xcrun simctl launch --terminate-running-process "$id" com.ski24.pccompanion.watchkitapp --fake-pc --page=1
xcrun simctl io "$id" screenshot "$STAGE/0-1.png"
xcodebuild -project "$project" -scheme PCCompanion -derivedDataPath "$STAGE/device" \
  -configuration Release -destination 'generic/platform=watchOS' -allowProvisioningUpdates build
app="$STAGE/device/Build/Products/Release-watchos/PCCompanion.app"
codesign --verify --deep --strict --verbose=2 "$app"
xcrun devicectl device install app --device "$WATCH_ID" "$app" --timeout 50
xcrun devicectl device process launch --device "$WATCH_ID" com.ski24.pccompanion.watchkitapp --timeout 30
xcrun devicectl device info apps --device "$WATCH_ID" --bundle-id com.ski24.pccompanion.watchkitapp --timeout 25
```

Debug and self-contained Release Windows cross-builds passed. Windows execution remains pending. The x64 PE includes WinRT, Windows SDK, NAudio WASAPI, Kestrel and runtime configuration. EXE SHA-256 for this copy is `3d868e10cca53964dd54effae00020a44b6f761f5f01eb7a2db3fabaa6ec37df`.

Simulator builds and device Release passed with the unused App Intents metadata warning. Both simulator sizes launched with fake data. Use page indices 0–4 or `--pad` with `--fake-pc`. On the larger simulator, tapped Switch output, verified the headphones level of 18%, turned the simulated Crown and swiped back to Playback. Captured all five pages and the larger trackpad. Signature and hardware provisioning verified. Installed and launched 1.1 (4) without simulator arguments on the physical Watch. See [handoff](APPLE_WATCH_HANDOFF.md) for outstanding measurements.

## 1.0.39 and Watch 1.2

The same versioned routes accept optional extensions. Panels can include `iqama` with an enabled flag and upcoming absolute Unix times from PrayerTimesModule. The Watch schedules non-repeating local alerts by UTC instant. The watchOS SDK marks the named sound initializer unavailable. No background polling or remote push service is needed.

The display panel offers `display.N` choices bound to the PC's current monitor inventory and selection revision. Selecting an offered target calls the tray's picker handler. A stale ticket or a missing monitor discards the gesture. The playback arrows use the current Windows media timeline for supported ten-second seeks. The active endpoint remains the only volume target.

For pointer controls, a `motionWindow` receipt allows at most three moves in flight. The PC accepts a sequence number once per ticket, buffers out-of-order movement, and never passes a missing sequence with a click. An acknowledged button, wheel event or keep-alive rotates the ticket. Timeout and close discard gaps and release any held button. Older clients keep working with single-use receipts.

Run `Watch/test-https.sh` and the .NET commands above. On Mac the updated suite passed 19 Swift, 113 Watch host, 18 prayer, 16 settings and 20 Move All tests. Both simulator sizes launched. Real Watch notification delivery, motion latency and the other hardware checks are in the [handoff](APPLE_WATCH_HANDOFF.md).

## 1.0.40 and Watch 1.3 (6)

Playback no longer reads or writes the Windows master. The host offers `videoUp` and `videoDown` only for a focused YouTube player or its player sliders in a supported YouTube HTTPS document. Each tap takes a fresh control ticket. Before invoking one fixed [YouTube volume shortcut](https://support.google.com/youtube/answer/7631406?hl=en), the PC rechecks approval, foreground window, focused UI Automation element and document. The window, element and URL binding stays on the PC. There is no client-supplied key, window, URL or volume fallback. Browsers that omit the required accessibility data leave these actions unavailable. The Watch controller toggle was removed.

The Watch coalesces adjacent movements over 24 ms with three requests at most. Kestrel offers HTTP/2 and HTTP/1.1 over TLS. On Windows, larger bursts start immediately and finish over short frames, with integer remainders flushed before direction reversals and button events. Held buttons and incomplete moves retain the 1.2 s cutoff. Only idle renewal and close can use the extra grace period up to 3 s. On a transient timeout or stale ticket the visible Watch pad drops input, closes and tries at most two fresh handshakes. Shutdown, actions, clicks, drags and motion are never retried.

On the Mac, run the portable commands above and `Watch/test-https.sh`. The baseline was 113 host checks and 19 Swift tests. Version 1.0.40 passed 131 host checks and 23 Swift tests including the pinned loopback transport, delayed renewal, automatic reconnect, interruption during drag, motion totals and separation of player and master volume. The other Mac runs passed 17 audio cycle, 20 Move All, 18 prayer and 16 settings checks. The Windows Debug cross-build completed with zero errors and warnings. Debug simulator builds launched on 40 and 46 mm watches. Release was signed, installed and launched on the paired Watch. The [handoff](APPLE_WATCH_HANDOFF.md) covers live browser, pointer and wake tests.

## 1.0.41 and Watch 1.4 (8)

On the PC, follow keyboard focus through the video surface or slider to its enclosing player. Recheck the active document and foreground window. Reject editors, unrelated controls, page focus and stale grants. The binding uses the player identity so changing focus within its surface does not invalidate the same video. No full-screen check or master-volume fallback is involved. The [YouTube shortcuts](https://support.google.com/youtube/answer/7631406?hl=en) remain limited to one approved Up or Down action.

The Windows workflow runs a windowed Chrome test with a temporary local fixture and a disposable profile. It checks the actual accessibility tree without issuing keys or operating a real account. Live YouTube still needs the [hardware check](APPLE_WATCH_HANDOFF.md). On the Mac, the commands above passed 134 Watch host checks and 24 Swift tests. The WPF and Chrome test cross-builds succeeded. The signed app launched on the paired Watch. Both simulator sizes show Prayer. Fine uses half the previous gain. Pointer reports adapt from 16 to 24 ms, with one trailing Windows frame for normal motion and two for larger bursts.

Watch 1.4 (8) negotiates up to four moves in flight. An older PC still limits that to its advertised three or one. Buttons retain the full ordering barrier. In a Mac HTTPS loopback comparison using 660 touch samples spaced 16 ms apart, six click barriers and 31–88 ms injected round-trip delays, mean time from simulated input to request dispatch changed from 17.97 ms (1.3) to 13.20 ms (1.4). Both runs used one session with zero lost relative distance. These individual samples measure client queuing only. Check actual pointer latency with the paired Watch and Windows PC.

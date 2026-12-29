# Apple Watch · Milestone 1

**The owner verified volume and mute on the physical Watch and Windows PC.** Keep the paired setup for the [remaining checks](#hardware-smoke-test-and-rollback). Local branch `feature/watch-volume-m1` started at `5e958024bb5470bf98c6b1778ba23d79b431223e`. The original USB test build uses `a1378b6240467ed094ab7c2b036c0a83b432d737`. No upload, publication, shutdown or installer change. This run covers milestone 1 only.

## Run the USB build on Windows x64

1. Copy the entire `PC-Companion-M1` folder to a fresh local folder. Keep all six DLLs beside `Windows-x64\PCCompanion.exe`. This unsigned local test build includes the .NET runtime. No installer, Git or SDK is required to run it.
2. Back up `%LOCALAPPDATA%\PCCompanion\Config` locally if it exists. Right-click the installed tray icon and choose **Exit**. Leave Stream Deck installed. Launch the local copy of `Windows-x64\PCCompanion.exe` and skip update offers. If the old version owns the tray, the new EXE just opens its popup.
3. Continue at **Pair on the home LAN** below. Use the IP under **PC address (IPv4)**. The paired Watch app is already installed.

## Optional source build

Use the included `PC-Companion-M1.bundle` in a local folder on Windows. The bundle contains the branch and its history. To recreate it on the Mac, run `git bundle create ../PC-Companion-M1.bundle feature/watch-volume-m1` in the repository. In PowerShell, from the folder with the bundle, use a fresh destination, Git and the .NET 8 SDK.

**Exit the installed tray instance before starting the debug app.** Both use the same user settings and single-instance pipe. Keep a backup of `%LOCALAPPDATA%\PCCompanion\Config`. Leave the installed Stream Deck plugin in place. Its CLI requests reach the running instance. Skip update offers during testing.

```powershell
git clone --branch feature/watch-volume-m1 .\PC-Companion-M1.bundle PC-Companion-M1
Set-Location PC-Companion-M1
git log -1 --oneline
git merge-base --is-ancestor a1378b6 HEAD
if ($LASTEXITCODE -ne 0) { throw "Wrong source revision" }
foreach ($test in Get-ChildItem Tests -Directory) {
    dotnet run --project $test.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw "Test failed: $($test.Name)" }
}
dotnet build App\PCCompanion\PCCompanion.csproj -c Debug -r win-x64
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$exe = (Resolve-Path .\App\PCCompanion\bin\Debug\net8.0-windows\win-x64\PCCompanion.exe).Path
Start-Process $exe
```

## Pair on the home LAN

**If Enable remote is disabled**, check Windows Settings → Network & internet → Ethernet or the connected Wi-Fi network. Windows reported Public on the first PC test. Only for a trusted home connection, choose [Private](https://support.microsoft.com/en-us/windows/experience/connectivity-networking/essential-network-settings-and-tasks-in-windows), then click **Refresh networks**. Keep the firewall on. If still blocked, use `Get-NetConnectionProfile | Select-Object InterfaceAlias,NetworkCategory,IPv4Connectivity` to check the active interface. A follow-up build at `b8a3b92` reports profile and adapter errors separately and recognizes more Ethernet types. The original USB build already supports switching a home profile to Private.

1. Right-click the PC Companion tray icon → **Apple Watch**. Select the trusted Windows **Private** Ethernet or Wi-Fi network, enable the remote and note the displayed IPv4 address. Only same-subnet private IPv4 is supported. No router port forwarding. Check the selected profile with [Get-NetConnectionProfile](https://learn.microsoft.com/en-us/powershell/module/netconnection/get-netconnectionprofile).
2. If Windows blocks inbound connections, open elevated PowerShell in the local folder containing `Windows-x64`. For a source build use the debug EXE path from the previous section instead. Use this [scoped rule](https://learn.microsoft.com/en-us/powershell/module/netsecurity/new-netfirewallrule) only for that path and IP. Decline broader rules. Remove or recreate this rule if the IP or executable changes.

```powershell
$exe = (Resolve-Path .\Windows-x64\PCCompanion.exe -ErrorAction Stop).Path
$ip = Read-Host "Private IPv4 shown by PC Companion"
New-NetFirewallRule -DisplayName "PC Companion Watch M1" -Direction Inbound -Action Allow -Profile Private -Program $exe -Protocol TCP -LocalAddress $ip -LocalPort 47832 -RemoteAddress LocalSubnet4
```

3. **Skip to step 5 on the installed Watch.** For a new install, open [the watch-only project](../Watch/PCCompanion.xcodeproj). On this Mac the only paid team is selected for watchOS device builds in ignored `Watch/Local.xcconfig`. On a different Mac sign in under Xcode → Settings → Apple Accounts. In PCCompanion → target PCCompanion → Signing & Capabilities keep automatic signing on and choose your paid team. Keep team IDs and provisioning materials out of Git.
4. **Install from Xcode.** With Xcode 27 and watchOS 27, put the Mac and Watch on the same Wi-Fi. Open Xcode → Open Developer Tool → [Device Hub](https://developer.apple.com/documentation/xcode/managing-your-simulated-and-physical-devices-in-device-hub) → **+** → **Pair Nearby Device…**. Keep this window visible. On the Watch open Settings → Privacy & Security → [Developer Mode](https://developer.apple.com/documentation/xcode/enabling-developer-mode-on-a-device). Enable it, restart and confirm if prompted. Select the Mac there. Use the normal Watch passcode for unlocking. For the pairing code, enter the current number from Device Hub on the Watch. If rejected, stop, cancel the pairing sheet and start a fresh session. Choose the physical Watch in Xcode and press Run. Earlier watchOS versions may require the paired iPhone connected by cable.
5. Select **Open pairing for 2 minutes** on the PC. Enter just its IP on the Watch. Tap Pair, compare **all six** fingerprint groups, then tap Matches only if identical. On the PC approve only the identical eight-character Watch code. Tap Connected on the Watch to see the paired code or edit the address. Save address verifies the previous identity. Use Pair again only for an intentional new pairing.

## API and verification

[JSON examples](watch-v1.json) include the pair digest, state and two alternative writes. Use HTTPS on port 47832. `POST /v1/pair` registers the pending digest. With `Authorization: Bearer <Watch token>`, `GET /v1/audio` returns current state and `POST /v1/audio` accepts that output ID and ticket plus absolute volume (0–100), explicit muted state or both. Every successful read or write returns a fresh single-use ticket. After 409 discard input and read again. See [protocol, reuse and exact Mac commands](APPLE_WATCH_CHECKS.md).

| Environment | Observed result |
|---|---|
| Mac | 10 Swift tests, 65 HTTPS/host checks with the network update, 68 audio cycle, window, prayer and settings checks, plus 14 offline updater checks passed. Stream Deck built. |
| watchOS 27.3 simulator | 40 and 46 mm launched. [42%](screenshots/watch-simulator.png) → [muted at 40%](screenshots/watch-muted-simulator.png) on the larger simulator. Default launch showed pairing. No runtime setup remains. |
| Fake host | Real pinned URLSession ↔ .NET Kestrel on Mac loopback. Confirmed 39% and muted. In a separate watchOS simulator app, restored the saved pairing from Keychain after relaunch and confirmed 38% with sound on. |
| Windows | Owner saw the running tray block a Public connection, then reported a successful Watch connection. Pairing survived a tray restart. Firewall scope and Stream Deck hardware checks remain pending. |
| Physical Watch | Verified Developer Mode, signed Release, installation of 1.0 (1) and launch on watchOS 27.0. Owner confirmed connection, Digital Crown volume and mute/unmute against Windows Sound. No discrepancy reported. Exact readings and wake latency were not recorded. |

## Hardware smoke test and rollback

| Physical test | Result |
|---|---|
| Pair, turn the Crown, mute and unmute | Passed by owner report. Watch and Windows matched. |
| Output switch during a turn | Passed by owner report. The Watch followed the new output, which kept its previous level. |
| Restart the tray and reconnect | Passed by owner report. Volume control resumed without pairing again. |
| Wake after 15 minutes with iPhone nearby | Pending. Record seconds to first Windows change and final Watch / Windows percentages. |
| Wake after 15 minutes on independent Watch Wi-Fi | Pending. Record the same measurements and any failures. |

- Before enabling and after disabling, `Get-NetTCPConnection -LocalPort 47832 -State Listen -ErrorAction SilentlyContinue` should return nothing. While enabled verify only the selected address listens. In both states try the tray, Switch Audio key, display brightness dial on a supported SDR monitor and popup. Verify the display target, key feedback and settings survive restart.
- Start quietly with no media playing. Compare output name, percent and mute against Windows Sound. Turn one step, reverse rapidly, mute and unmute. Change volume on Windows. Record target, confirmed and Windows percentages. Switch output through Windows and Stream Deck during a turn. Verify the new endpoint keeps its own level, and the key, tray and Watch agree on output.
- Lower wrist for 15 minutes. Wake, turn and time the first confirmed Windows change. Repeat with the phone nearby and independently on home Wi-Fi, using iPhone Settings to disable Bluetooth and Wi-Fi temporarily. Restore both afterwards. Record seconds, absolute error in percentage points and failures for each run. Interrupt Wi-Fi and restart the tray. Expect fresh state, no replay and no re-pairing. Finally revoke the selected Watch, verify rejection and pair again if desired.
- Disable remote, exit the test tray and restart the installed tray to roll back. If added, remove the firewall rule with `Remove-NetFirewallRule -DisplayName "PC Companion Watch M1"`. Disabling preserves pairing. Revoking removes that Watch. To reset all trust, move `Config\watch.dat` aside while the tray is stopped and pair again.

**Next Codex prompt**

> Continue milestone 1 on Windows. The owner verified Crown volume, mute, output switching and reconnection after restarting the tray. Keep the current pairing. Read docs/APPLE_WATCH_HANDOFF.md. Run the Windows tests, verify the remaining hardware checks with me, record wake times, final volume error and failures, and fix milestone 1 issues only. Preserve my edits. No uploads, shutdowns or later milestones in this run.

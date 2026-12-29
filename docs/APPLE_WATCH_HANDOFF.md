# PC Companion for Apple Watch 1.1 (4)

## Windows 1.0.38 installer

Download [PCCompanion-Setup-1.0.38.exe](https://github.com/Ski-24/PC-Companion/releases/download/v1.0.38/PCCompanion-Setup-1.0.38.exe) on the Windows PC. Exit the tray app, run the installer under the same Windows user, then open **Apple Watch**, select the existing pairing and choose **Allow controls and trackpad**. For new pairings, follow the fingerprint instructions below. Use the installed path under `%LOCALAPPDATA%\PC Companion` for any scoped firewall rule. This installer includes the 1.0.37 window changes.

## Earlier portable development build

**Start on Windows.** The Watch update is installed. The existing volume-only tray still handles audio. The other pages require the matching Windows build. Keep your pairing.

1. Copy the whole `PC-Companion-Watch-1.1` folder from the USB to a **new local folder**. Keep the previous build. Back up `%LOCALAPPDATA%\PCCompanion\Config` locally. Right-click the old PC Companion tray icon and choose **Exit**.
2. Run `Windows-x64\PCCompanion.exe` from that local folder with all six DLLs beside it. This is an unsigned, self-contained x64 test build. Skip update offers. Leave the Stream Deck plugin installed.
3. Tray → **Apple Watch** → select your Watch → **Allow controls and trackpad**. Confirm on the PC. **Allow Shut Down PC** is a separate permission. Leave it off during testing.
4. In PC Companion settings, configure at least two audio outputs. Pause playback and keep both levels low. On the Watch swipe left once to **Playback** and tap **Switch output**. It should return to Volume with the next configured output's own level.

## Use the Watch

| Page | Actions |
|---|---|
| [Volume](screenshots/watch-volume-simulator.png) | Turn the Crown, tap mute. Tap Connected → Crown speed to cycle Fine, Normal (default) and Fast. |
| [Playback](screenshots/watch-playback-simulator.png) | Switch output, previous, play/pause and next where offered. [Trackpad](screenshots/watch-trackpad-simulator.png) opens a separate surface. Slide, tap for left click, tap Right for right click, or tap Drag then slide and lift to release. Turn the Crown to scroll. Tap the speed multiplier to adjust it. |
| [Display](screenshots/watch-display-simulator.png) | Uses the PC-selected display. Tap a level, turn, then tap Done. Brightness and eligible dim at zero, or HDR with supported SDR balance and global Auto HDR. |
| [Shortcuts](screenshots/watch-shortcuts-simulator.png) | PC prayer countdown, controller to mouse, configured Couch and Morning modes. Optional Shut Down PC is at the bottom and requires a two-second hold and separate confirmation. |
| [Windows](screenshots/watch-windows-simulator.png) | Move or return a group or individual app using the PC's destinations. Up to 16 apps per direction are shown. |

## Connection and rollback

Use a trusted **Private** home network and the same subnet. If the connection is blocked after changing the EXE path, use this [scoped rule](https://learn.microsoft.com/en-us/powershell/module/netsecurity/new-netfirewallrule) in elevated PowerShell from the local copy. Keep the firewall on and avoid router forwarding.

```powershell
$exe = (Resolve-Path .\Windows-x64\PCCompanion.exe -ErrorAction Stop).Path
$ip = Read-Host "PC address (IPv4) shown by PC Companion"
New-NetFirewallRule -DisplayName "PC Companion Watch 1.1" -Direction Inbound -Action Allow -Profile Private -Program $exe -Protocol TCP -LocalAddress $ip -LocalPort 47832 -RemoteAddress LocalSubnet4
```

For a changed address, tap Connected or PC settings and save the new IP. For a **new pairing only**, open pairing on the PC for two minutes, enter its IP on the Watch and verify all six fingerprint groups before tapping Matches. Approve the identical eight-character Watch code on the PC.

To roll back, select **Limit to volume and mute** or **Disable remote**, exit the tray and restart the previous EXE. Revoking deletes that Watch's access. If you created the new rule, remove it with `Remove-NetFirewallRule -DisplayName "PC Companion Watch 1.1"`. For the original Watch code use the local `feature/watch-volume-m1` branch in a separate worktree.

## Results and next checks

- **Real Watch and PC, original build** — owner confirmed volume and mute matched Windows, a PC-side output switch retained the new level, and a tray restart preserved pairing. The Crown felt slow. Exact percentages and wake times were not recorded.
- **Mac, new build** — 101 host checks, 16 Swift tests, 68 existing app checks and 14 offline updater checks passed. The Swift client cycled the simulated endpoint over pinned HTTPS and read back its 9% level. Shutdown used fakes only. Stream Deck compiled. WPF and UpdatePopup cross-built.
- **Simulator** — 40 and 46 mm launched with simulated data. Switch output returned to Volume with the simulated headphones at 18%. Physical Watch installation and launch of 1.1 (4) verified. New Windows actions and Crown feel still need hardware verification.
- **Hardware pending** — with remote off and on, verify tray, Stream Deck key/dial and settings. Check `Get-NetTCPConnection -LocalPort 47832 -State Listen -ErrorAction SilentlyContinue` for no listener when off and only the selected IP when on. Turn, reverse, switch mid-turn from PC, then switch from Watch. Compare both final percentages and mute. After 15 minutes wrist down, time wake to first Windows change with phone nearby and again on Watch Wi-Fi alone. Record seconds, absolute percentage error and failures. Restart tray and retry.
- Compare supported media, HDR, Auto HDR, levels, controller, scenes, countdown and window moves with tray and Stream Deck. Change monitor during a turn. Test pointer speed and latency, tap, right, drag and scroll on a harmless window. Interrupt a drag by exiting or losing Wi-Fi and verify release within about 1.3 seconds. Leave shutdown tests entirely on fakes.

## Source and Windows checks

The local work began at `12ba5a2` after milestone 1 (original base `5e95802`). Code `4e68c63` has the same tree as transfer revision `25e1da2ba7d24f33844bf270050dce4ecb2bc703` on `feature/apple-watch-remote`. The transfer history omits local author contact details. The bundle adds these docs. [API examples](watch-v1.json) cover `/v1/audio`, `/v1/controls`, `/v1/display`, `/v1/control` and `/v1/pad`. See [checks and protocol](APPLE_WATCH_CHECKS.md).

With Git and .NET 8, run these commands in the copied folder after exiting the tray. Use a fresh source destination.

```powershell
git clone --branch feature/apple-watch-remote .\PC-Companion-Watch-1.1.bundle watch-src
Set-Location watch-src
git merge-base --is-ancestor 25e1da2 HEAD
if ($LASTEXITCODE -ne 0) { throw "Check the source revision" }
foreach ($test in Get-ChildItem Tests -Directory) {
    dotnet run --project $test.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw "Failed $($test.Name)" }
}
dotnet build App\PCCompanion\PCCompanion.csproj -c Debug -r win-x64
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Start-Process .\App\PCCompanion\bin\Debug\net8.0-windows\win-x64\PCCompanion.exe
```

**Next Codex prompt**

> Continue on Windows with docs/APPLE_WATCH_HANDOFF.md. Preserve pairing. Run the Windows tests and verify Watch-initiated output changes, Crown feel and accuracy, wake times, everyday controls and trackpad with me. Test shutdown only with fakes. Record observed results, fix failures and rerun affected tests.

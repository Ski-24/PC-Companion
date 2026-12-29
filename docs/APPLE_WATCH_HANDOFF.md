# PC Companion 1.0.39 and Apple Watch 1.2 (5)

Download [PCCompanion-Setup-1.0.39.exe](https://github.com/Ski-24/PC-Companion/releases/download/v1.0.39/PCCompanion-Setup-1.0.39.exe) on Windows. Exit the old tray app and run Setup under the same Windows user. For an existing pairing choose **Apple Watch** in the tray, select the Watch and choose **Allow controls and trackpad**. New pairings start with volume and mute. Watch installation uses the separate [Xcode project](../Watch/PCCompanion.xcodeproj).

## Swipe between pages

| Page | Actions |
|---|---|
| [Speakers](screenshots/watch-volume-simulator.png) | Turn the Crown, tap mute, or use Switch output below the device name. Set up two or three outputs in Windows first. Tap Connected to change Crown speed. |
| [Playback](screenshots/watch-playback-simulator.png) | Up/down adjust master volume by two points. The center plays or pauses. Left/right seek ten seconds when supported, otherwise skip tracks. Additional track buttons appear when the player supports both. |
| [Display](screenshots/watch-display-simulator.png) | Tap the monitor name, choose an addressable display, then select a level and turn the Crown. The PC tray and Stream Deck follow the selection. HDR, SDR, Auto HDR and dim retain the Windows rules. |
| [Shortcuts](screenshots/watch-shortcuts-simulator.png) | Controller to mouse, prayer countdown and Iqama alerts. The two former scene actions have been retired, including their Stream Deck keys. |
| Windows | Move or return windows using the destinations offered by the PC. |
| [Power](screenshots/watch-power-simulator.png) | Shut Down PC requires an extra per-Watch permission on the PC, a two-second hold, and a separate confirmation. Test only with fakes. |

In Playback open [Trackpad](screenshots/watch-trackpad-simulator.png). Tap for a click, slide to move, tap Right for right-click, or tap Drag then slide and lift to release. Scroll with the Crown. Tap the multiplier to adjust sensitivity. Done exits.

**Iqama alerts** require a visible Prayer card, a configured prayer location, and Iqama sound enabled with nonzero volume in Windows. Turn on Iqama alerts in Watch Shortcuts and allow notifications. The PC supplies future times for today and tomorrow in the prayer location. Tomorrow uses the PC's calculated timetable until the next daily refresh. Open the app while connected daily and after a PC schedule or preference change. A disconnected Watch retains previously scheduled reminders until it syncs or they expire. Turn off alerts on the Watch to cancel immediately. Delivery uses the system notification sound and haptic settings.

## Connection and rollback

Use a trusted **Private** home network and the same subnet. If the connection is blocked after changing the EXE path, use this [scoped rule](https://learn.microsoft.com/en-us/powershell/module/netsecurity/new-netfirewallrule) in elevated PowerShell for the installed EXE. Keep the firewall on and avoid router forwarding.

```powershell
$exe = (Resolve-Path "$env:LOCALAPPDATA\PC Companion\PCCompanion.exe" -ErrorAction Stop).Path
$ip = Read-Host "PC address (IPv4) shown by PC Companion"
New-NetFirewallRule -DisplayName "PC Companion Watch 1.2" -Direction Inbound -Action Allow -Profile Private -Program $exe -Protocol TCP -LocalAddress $ip -LocalPort 47832 -RemoteAddress LocalSubnet4
```

For a changed address, tap Connected or PC settings and save the new IP. For a **new pairing only**, open pairing on the PC for two minutes, enter its IP on the Watch and verify all six fingerprint groups before tapping Matches. Approve the identical eight-character Watch code on the PC.

To roll back, select **Limit to volume and mute** or **Disable remote**, exit the tray and run the [previous installer](https://github.com/Ski-24/PC-Companion/releases/tag/v1.0.38). Revoking deletes that Watch's access. If you created the new rule, remove it with `Remove-NetFirewallRule -DisplayName "PC Companion Watch 1.2"`. For the original Watch code use the local `feature/watch-volume-m1` branch in a separate worktree.

## Reproduce and verify

Version 1.0.39 starts at 1.0.38 commit `7299aca`. See [API examples](watch-v1.json) and [test commands](APPLE_WATCH_CHECKS.md). Windows PowerShell with Git and .NET 8 in a fresh folder follows.

```powershell
git clone --branch v1.0.39 --single-branch https://github.com/Ski-24/PC-Companion.git watch-src
Set-Location watch-src
foreach ($test in Get-ChildItem Tests -Directory) {
    dotnet run --project $test.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw "Failed $($test.Name)" }
}
dotnet build App\PCCompanion\PCCompanion.csproj -c Debug -r win-x64
```

The owner confirmed volume, mute, external output changes, tray restart recovery and basic trackpad use on earlier hardware builds. The previous touch surface felt choppy. The new version passed 113 host checks and 19 Swift tests including pinned transport, plus the prayer, settings and window tests on Mac. The [Windows workflow](../.github/workflows/windows-installer.yml) exercises fresh installation and upgrade from 1.0.38 on isolated runners. Simulator screenshots show fake data.

**Next Codex prompt**

> Verify 1.0.39 on the physical PC and Watch. Preserve pairing. Check mute and final levels after wake with iPhone nearby and Wi-Fi alone. Switch outputs and displays mid-turn, compare playback and Stream Deck behavior, and check one real Iqama notification after lowering the wrist. Compare slow pointer strokes, drag release after interruption, click order and latency with the controller. Record wake time, final percentage error and any failures. Use fakes only for shutdown.

# PC Companion by Ski-24

[![Latest release](https://img.shields.io/github/v/release/Ski-24/PC-Companion?display_name=tag&sort=semver&cacheSeconds=600)](https://github.com/Ski-24/PC-Companion/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Ski-24/PC-Companion/total?cacheSeconds=600)](https://github.com/Ski-24/PC-Companion/releases)
[![Commits since latest release](https://img.shields.io/github/commits-since/Ski-24/PC-Companion/latest?cacheSeconds=600)](https://github.com/Ski-24/PC-Companion/commits/main)
[![Last commit](https://img.shields.io/github/last-commit/Ski-24/PC-Companion)](https://github.com/Ski-24/PC-Companion/commits/main)
[![Repo size](https://img.shields.io/github/repo-size/Ski-24/PC-Companion)](https://github.com/Ski-24/PC-Companion)
[![Top language](https://img.shields.io/github/languages/top/Ski-24/PC-Companion)](https://github.com/Ski-24/PC-Companion)
[![License: GPL v3](https://img.shields.io/badge/license-GPLv3-blue)](LICENSE)

PC Companion is a Windows 10 and 11 system tray app for multi-monitor window management,
HDR, brightness, audio switching, DualSense mouse controls and prayer reminders. Control it
from the tray or an optional Elgato Stream Deck plugin.

**[Download the latest release](https://github.com/Ski-24/PC-Companion/releases/latest)** ·
[Installation](#download--install) · [Build from source](#build-from-source-developers)

To recommend this app, right-click the tray icon and choose **Copy GitHub link**.
On GitHub, search for `user:Ski-24 PC-Companion`.

<p align="center">
  <img src="docs/screenshots/move-all-apps.png" alt="PC Companion by Ski-24 showing the Move All Apps button, display picker and audio controls with sample values" width="360">
</p>

## Features

Every card has an in-app **( ? ) Help** button; the descriptions below mirror it.

- **Controller to Mouse** — one switch enables Gopher360 and DualSense controls. On DualSense, the
  left stick moves the pointer, the right stick scrolls, Cross clicks or drags, and the
  D-pad sends arrow keys. Press **L1 + R1** together to cycle through three pointer speeds.
  Click a YouTube video to focus it before using the D-pad to seek
  and change volume. Slide one finger on the touchpad to move, tap or press to click, and
  slide two fingers to scroll vertically or horizontally. PC Companion requests Bluetooth
  touch reports automatically when enabled. If you also use DualSense Client, turn off its
  **Touchpad Mouse** and virtual controller to avoid duplicate input.
  If an older DirectInput game loses access to the DualSense over Bluetooth, turn off the
  Controller to Mouse switch and power-cycle the controller before playing.
  Gopher360 continues using its own `config.ini` for its controller mappings and cursor speed.

- **Audio** — cycles the Windows default playback device through your configured outputs.
  Set **two** devices for a simple toggle, or add an optional **third** in **Settings** to
  rotate through all three. Selecting an output already in another slot swaps the two slots.
  Open a dropdown to refresh the list of available devices. Disconnected or failed outputs
  are skipped automatically.
  if no alternative is available, the current output is kept. Devices rejoin the cycle
  when they become available again, without needing to change your configured slots.
  Compatible main-output driver renames are also healed automatically (for example,
  `Speakers (E1x2 OTG)` becoming `Playback 1/2 (E1x2 OTG)`).
  If switching stops working, a device's name probably changed
  (driver update, reconnect, or a Windows rename) — just re-select the devices in **Settings**.

- **Display** — the HDR / display card:
  - With multiple displays connected in Extend mode, use the display picker to control
    one monitor at a time. Brightness, HDR, SDR Balance, and the corresponding Stream Deck
    controls follow that selection. SDR Balance is saved separately for each monitor.
  - **Auto HDR** applies across Windows.
  - **Display Brightness** drives your monitor over **DDC/CI** in SDR and HDR. Some
    monitors require Adjustable HDR in their on-screen menu. If it doesn't work: enable
    DDC/CI in the monitor's own menu, turn **Eco Mode** off, and try disabling
    G-Sync/FreeSync/VRR or ELMB/ULMB motion-blur reduction. Some docks/adapters block
    DDC/CI entirely.
  - **SDR Balance** adjusts SDR-content brightness while HDR is on. It's app-controlled and
    may not *exactly* mirror the Windows Settings slider.
  - **Dim** works at any brightness in HDR. In SDR it appears at **0%** brightness.
    Each display in Extend mode keeps its own dim level while you switch between displays.
    Raising brightness in SDR or switching HDR off clears the dim. Some exclusive fullscreen
    or hardware-overlay video surfaces can bypass the per-display effect.

- **Move All Apps** moves desktop windows, including the active app, from your primary
  monitor to the first extended secondary display. The same button becomes **Bring Back**
  and returns the moved windows to their original positions where possible. Both actions
  open minimized windows. Other windows already on the second display stay there.
  The list resets when you exit PC Companion. Modal dialogs, borderless fullscreen
  windows and detected games stay put. Detection uses window properties, engine names
  and common game installation folders. Some windowed games can be missed.

- **Prayer Times** — next prayer name + live countdown. It counts down to the **adhan**
  (call to prayer) first; once the adhan passes it counts down to that prayer's **iqama**.
  For **Qatar**, official times are fetched **online** from the Ministry of Awqaf when
  available (toggleable in Settings), otherwise they're **calculated offline**; iqama =
  adhan + your per-prayer **offsets**. Per-country calculation presets are included.
  Iqama Sound is opt-in. Hiding or removing this card immediately mutes reminders and
  previews. Adding it back restores your sound preference. The Stream Deck countdown
  continues when the card is hidden.

The popup anchors to the bottom-right of the current monitor's work area and scrolls
internally on small / high-DPI displays. Everything is configured in the popup's own
collapsible **Settings** — audio devices, theme, prayer location, method and display toggles.

<p align="center">
  <img src="docs/screenshots/settings-overview.png" alt="Settings menu" height="800">
  &nbsp;
  <img src="docs/screenshots/settings-detail.png" alt="Settings expanded" height="800">
</p>

## Text from your iPhone or Watch

With Windows 1.0.44 and updated apps, open Playback and use the trackpad to
click a supported text box, such as a web search field. Type on that device
and tap **Send**. Windows checks that the same editable field is still focused.
The user submits the search separately. Re-click if the field or selection changes.

Only the device that clicked receives a short-lived typing offer. The PC sends
no field contents. There is no clipboard or key injection fallback. Passwords,
read-only fields, terminals and unsupported custom editors are excluded. This
feature needs controls access and can be disabled by limiting that device to
volume and mute in **Settings → Wireless**.

## Shared settings

With Windows 1.0.43 and the updated Apple apps, tap the gear on iPhone or
the **Settings** gear on the Watch. Edit the three audio slots, theme, prayer location,
method, clock, online times, Iqama sound and volume, or the display switches.
The PC saves changes and sends the active colors and available choices back to
each connected app. The display switches control which controls are shown.
Iqama volume controls playback on the PC. Notification permission stays local.

Devices need Controls or Full access. To restrict a device, use **Settings →
Wireless** on Windows and switch it to volume only or revoke it.

## Apple Watch remote

The watch-only app connects directly to the tray on a trusted Private home network.
Remote access starts off. Left-click the tray icon and open **Settings → Wireless**.
Enable the remote on your Private network, open pairing for two minutes and
compare all six fingerprint groups. Check the device code before choosing
**Approve full access**. This grants volume, playback, trackpad, display, window,
prayer and shutdown controls together. Each shutdown still requires a hold and
confirmation. Select a paired device here to limit or revoke access. Existing
devices keep their permissions after an upgrade.

Use **Switch output** below the current speaker name and tap the display name to choose a monitor. To adjust YouTube volume, click the player on your PC or tap it with the trackpad. Playback ± changes only the focused player. The first page retains Windows master volume. Left and right seek ten seconds where supported. On **Prayer**, enable **Iqama alerts** to schedule reminders from the PC prayer times. The Windows Prayer card and Iqama sound must be enabled. Open the Watch app daily to refresh times. Power has its own page.

Install PC Companion 1.0.44 or newer on Windows. The watch-only app is built separately in Xcode from the Watch folder.
See the [setup and hardware test guide](docs/APPLE_WATCH_HANDOFF.md) and
[protocol, reuse decisions and test commands](docs/APPLE_WATCH_CHECKS.md).

## Download & install

> **Most users want this section.** No SDK, no runtime, no admin rights.

1. Download the `PCCompanion-Setup-<version>.exe` installer from the
   [**Releases**](https://github.com/Ski-24/PC-Companion/releases/latest) page.
2. Run it. During setup you can tick:
   - **Create a desktop shortcut** (off by default)
   - **Start PC Companion when I sign in to Windows** (on by default — launches silently to the tray)
   - **Install Stream Deck support** (off by default — see below)
3. Launch it from the Start Menu (or it starts itself at next sign-in).

**Requirements:** 64-bit Windows 10 or 11. **That's it** — the build is self-contained,
so the .NET runtime is bundled in and nothing else needs installing. It installs per-user
to `%LocalAppData%\PC Companion` (no UAC prompt) and registers a normal entry under
**Settings → Apps** / **Control Panel → Programs**, so you can update or remove it like any
other app.

**Windows installation warnings** can appear for unsigned or unfamiliar downloads.
Check the release source and publisher before installing. See [Windows signing](docs/Publishing.md)
for the signing process and its limits.

**Updates** are checked at startup and every three minutes while PC Companion runs.
Open the green banner in the tray popup to review the notes and choose
**Update now**, press Escape, or click outside to dismiss them. The updater checks
the matching release filename, download address, size and SHA-256 digest from GitHub
before it runs the installer.

**Uninstall:** Settings → Apps → *PC Companion* → Uninstall. It preserves your settings by
default (it asks before removing your config or any Stream Deck files it installed).

## Stream Deck support

The optional plugin is a **controller layer** — it doesn't replace the app; it calls the
installed `PCCompanion.exe` so the app remains the single backend that actually does the
work (HDR, audio, Gopher360…). Keys show live status read from the app.

<p align="center">
  <img src="docs/screenshots/streamdeck.png" alt="PC Companion actions on a Stream Deck" width="430">
</p>

- **Keypad actions:** Show Popup, Move All Apps, Move Apps, Bring Apps Back, Toggle Gopher360 (Controller to Mouse card), Switch Audio, Prayer, Toggle HDR,
  Toggle Auto HDR, Rotate Second Monitor
- **Stream Deck + dials:** Display Brightness, SDR Balance, Dim (rotate to set 0–100%,
  push to open the popup)

Add **Move All Apps** for one-press moves and returns. Leave the key title blank so it
can show the next action. The key shares the same return list with the tray button.

**Rotate Second Monitor** switches between Landscape and Portrait (flipped) with one press.
It targets the first extended non-primary monitor in Windows display order, independent of
the display picker. The key shows the current orientation. With a single display or mirrored
screens, the shortcut skips rotation.

Existing **Move Apps** and **Bring Apps Back** keys still select a single app. Press
once to browse and twice within half a second to move that app's windows. These are
manual overrides, so check the selected app before moving it.

**Install it** via the installer checkbox above (recommended). The installer copies the
plugin to `%AppData%\Elgato\StreamDeck\Plugins\com.abdulla.pccompanion.sdPlugin`, detects
an existing copy (offering repair/skip), and refreshes existing copies during automatic updates. By
default each action points at the installed `%LocalAppData%\PC Companion\PCCompanion.exe`,
so there's nothing to configure — the per-action **EXE path** field is only needed if you
installed the app somewhere custom. Restart the Stream Deck app if the actions don't appear.

## Build from source (developers)

**Prerequisites**

| To build… | You need |
|-----------|----------|
| The app | [.NET 8 SDK](https://dotnet.microsoft.com/download) |
| The installer | [Inno Setup 6](https://jrsoftware.org/isdl.php) (`winget install JRSoftware.InnoSetup`) |
| The Stream Deck plugin | [Node.js 20+](https://nodejs.org) |

**Build & run the app**

```powershell
git clone https://github.com/Ski-24/PC-Companion.git
cd PC-Companion
dotnet build App\PCCompanion\PCCompanion.csproj -c Debug
.\App\PCCompanion\bin\Debug\net8.0-windows\PCCompanion.exe
```

Or open `App\PCCompanion\PCCompanion.csproj` in Visual Studio 2022 (17.8+) and press F5.

**Run the regression tests** on Windows. They use simulated windows and audio,
isolated settings and an invisible WPF host.

```powershell
foreach ($test in Get-ChildItem Tests -Directory) {
    dotnet run --project $test.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw "Test failed: $($test.Name)" }
}
```

**Publish a standalone build** (what the installer packages — produces the self-contained,
single-file exe plus the WPF native DLLs):

```powershell
dotnet publish App\PCCompanion\PCCompanion.csproj -r win-x64 -c Release `
    --self-contained -p:PublishSingleFile=true -o publish
```

**Build the Stream Deck plugin** before compiling the installer. The plugin is optional
at install time. Its compiled files are required at build time.

```powershell
Push-Location StreamDeckPlugin
npm ci
npm run build
Pop-Location
```

**Build a local test installer** after publishing the app and building the plugin.

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" Installer\PCCompanion.iss
```

This produces an unsigned build under `Installer\Output`. For a signed build, follow
[the publishing instructions](docs/Publishing.md).

## Configuration & logs

Settings and logs live under **`%LocalAppData%\PCCompanion`** (note: no space — separate
from the install dir `%LocalAppData%\PC Companion`). They are **not** in the repo and are
preserved across updates/reinstalls: `Config\settings.json`, state files, daily
`Logs\app-YYYY-MM-DD.log`, and `status.json` (the live status the Stream Deck plugin reads).

## Project layout

| Path | Purpose |
|------|---------|
| `App/PCCompanion/` | The WPF app (C# namespace `PCCompanion`) |
| &nbsp;&nbsp;`PopupWindow.xaml(.cs)` | Tray popup, the five cards, and the mode buttons |
| &nbsp;&nbsp;`*Service.cs` / `*Manager.cs` | Feature logic (brightness, HDR, SDR, audio, gopher) |
| &nbsp;&nbsp;`Prayer*.cs` | Prayer-time calculation, presets, countdown |
| &nbsp;&nbsp;`AppPaths.cs` | Runtime data location |
| `StreamDeckPlugin/` | The Elgato Stream Deck plugin (TypeScript; built with rollup) |
| `Installer/PCCompanion.iss` | Inno Setup installer script |
| `Tools/Gopher360/` | Gopher360 binary, embedded into the EXE at build time |
| `Icons/` | App icon (embedded) |
| `Scripts/` | Legacy standalone PowerShell helpers (superseded by the C# managers) |

## Tech notes

- **Stack:** .NET 8, WPF with `UseWindowsForms=true` (the tray icon uses `NotifyIcon`);
  the Stream Deck plugin is TypeScript on the Elgato SDK v3 with legacy settings support (Node 20).

## Credits & license

This app bundles **[Gopher360](https://github.com/Tylemagne/Gopher360)** (embedded as a
resource) — full credit to its authors.

Gopher360 is free software, licensed under the **GNU General Public License v3**: you can
redistribute it and/or modify it under the terms of the GPL as published by the Free
Software Foundation, either version 3 of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but **WITHOUT ANY
WARRANTY**; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR
PURPOSE. See the GNU General Public License for more details
(<http://www.gnu.org/licenses/>).

The installer includes the [GNU GPL v3 license text](LICENSE) as `LICENSE.txt`.

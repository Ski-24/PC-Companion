# Publishing PC Companion by Ski-24

## Windows signing

The [GPL license](../LICENSE) describes software distribution rights. Windows uses an Authenticode signature to verify who published an executable. SmartScreen also considers reputation. A new download can still trigger a warning after signing. See [Microsoft’s SmartScreen guidance](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

For GitHub releases, get a publicly trusted code signing certificate or a managed signing service. The [SignPath Foundation](https://signpath.org/apply) accepts applications from open-source projects. Approval and integration with its build process are separate steps. Microsoft also describes [Store distribution and other signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options).

### Build with a Windows certificate

1. Use the [build instructions](../README.md#build-from-source-developers) to publish the app and compile the plugin. Keep the version in the project and installer in sync.
2. Install [SignTool](https://learn.microsoft.com/en-us/dotnet/framework/tools/signtool-exe) from the Windows SDK. The signing provider must expose the certificate and its private key through the current user's Personal certificate store. A hardware token can require a separate approval.
3. From the repository root, supply the public certificate thumbprint and the provider's RFC 3161 timestamp URL. The thumbprint identifies the key. Do not put private keys, passwords or tokens in the repository.

```powershell
Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Select-Object Subject, Thumbprint, NotAfter, HasPrivateKey

.\Installer\Build-SignedInstaller.ps1 -Thumbprint '<40 hex characters>' -TimestampUrl '<provider URL>'
```

Use `-SignTool` or `-Compiler` to specify the full path when necessary. The script signs the published app and enables [Inno Setup signing](https://jrsoftware.org/inno-setup/documentation/topic_setup_signtool.htm) for the installer, uninstaller and temporary setup copies. It checks the app and final installer signatures and timestamps, then prints the installer's SHA-256 digest. Treat any error as a failed build. Running the regular Inno compiler without the signing script creates an unsigned test installer.

## GitHub release

Keep the existing repository URL, installer ID, executable name and plugin UUIDs for upgrades. Use a stable tag like `v1.0.34` with the matching asset `PCCompanion-Setup-1.0.34.exe`. The updater checks the [release asset metadata](https://docs.github.com/en/rest/releases/assets) and requires the exact repository URL, filename, size and SHA-256 digest. The digest verifies the download against GitHub’s metadata. The publisher signature provides an independent identity check.

Suggested GitHub description

> PC Companion by Ski-24 brings multi-monitor window controls, HDR, brightness, audio switching, DualSense and Stream Deck support to the Windows tray.

Suggested topics

`windows` · `system-tray` · `multi-monitor` · `window-management` · `hdr` · `brightness-control` · `audio-switcher` · `dualsense` · `stream-deck` · `prayer-times` · `wpf`

## Checks before a public release

- On a Windows test machine, upgrade an existing install. Check settings, startup choice, shortcuts and the installed plugin. Check the publisher on both setup and the installed executable.
- Try two monitors with different scaling. Leave a game focused, minimize another app and keep an unrelated window on the second monitor. Move All should open the minimized window on the second display. Bring Back should leave the game and unrelated window alone.
- Check the update banner with long release notes. Move the pointer to the footer, scroll and click outside. Confirm a failed download leaves a usable retry button.
- Remove the Prayer card with Iqama Sound enabled. Check that no sound plays across the next reminder and that adding the card back does not replay the missed reminder.
- On a Stream Deck, check the new Move All Apps key, existing single-app keys and dials before and after a profile change.

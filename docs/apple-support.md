# PC Companion support

**PC Companion by Ski** for iPhone and **PC Companion Watch by Ski** for Apple Watch let you control the PC Companion tray app on your own network. Each app pairs independently. You need a Windows x64 PC and a trusted private home network. The iPhone app requires iOS 17 or later. The Watch app requires watchOS 10 or later.

## Connect a device

1. Install the latest [Windows release](https://github.com/Ski-24/PC-Companion/releases/latest). Open the PC Companion tray popup and choose **Settings → Wireless**.
2. Enable remote access and start pairing. Open the Apple app and enter the PC's private IPv4 address. Allow Local Network access if prompted.
3. Compare the certificate fingerprint on both screens. Only accept it when all groups match. Verify the device code and approve the device on the PC. Choose the minimum permissions you need.
4. Start with playback paused and volume low. Turn the Crown on Watch or use the iPhone volume dial. Tap to mute.

## Troubleshooting

- **No connection** — Keep the PC awake and the tray app running. Check that both devices are on the same private home network. Avoid guest Wi-Fi. If the PC address changed, enter the new one in Connection. Keep the firewall on and do not forward ports on the router.
- **Trust error** — Stop and check that the address belongs to your PC. Check the fingerprint again before approving a new pairing.
- **Missing controls** — Check the device's permissions in Wireless. Some controls also depend on the active player, available displays and PC settings.
- **Typing** — Click an editable field with the Playback trackpad. Tap Send while the same field still has focus. The app excludes passwords and some custom fields. Never enter confidential text through the remote.
- **Iqama reminders** — In PC settings, show the Prayer card, select the location and enable Iqama sound above zero. Open Prayer on each device, enable alerts and allow notifications. The device saves upcoming times from your PC. It can remind you offline until the schedule runs out. Reconnect regularly for the latest times, especially after changing location or offsets. Check Focus and notification settings if alerts are silent.
- **Stop access** — Revoke the device or disable the remote in Wireless. Turn off Iqama alerts on the Apple device to stop saved reminders immediately.

## Contact support

[Open a support issue](https://github.com/Ski-24/PC-Companion/issues/new) with your app versions and steps to reproduce the problem. Issues are public. Omit IP addresses, credentials, pairing codes, personal information and private screenshots.

[Privacy policy](apple-privacy.md)

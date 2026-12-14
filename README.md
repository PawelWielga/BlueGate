# BlueGate

Manual Bluetooth audio connections for shared Windows 11 PCs.

BlueGate aims to keep headphones, headsets, microphones and speakers paired without letting Windows take over a device until the user explicitly connects it.

## Planned features

- Per-device manual or automatic connection policy.
- Connect and disconnect from a lightweight system tray app.
- Custom device names and persistent configuration.
- No changes to Bluetooth keyboards, mice or the Bluetooth adapter itself.
- Polish and English interface.

## Technology

.NET 10 LTS, WPF, MVVM, Windows Bluetooth and PnP APIs.

## Status

Experimental (0.1.0). The first milestone is validating a reversible device-specific blocking mechanism on physical Windows 11 hardware. Disabling audio profile nodes is not necessarily equivalent to preventing the underlying Bluetooth connection. This distinction must be tested before building the production UI.

## Development roadmap

1. Reversible technical proof of concept for classic Bluetooth audio.
2. Native C# device enumeration and manual connection backend.
3. WPF interface and system tray integration.
4. Persistent per-device policies and optional startup.
5. Windows build pipeline, hardware validation and installer.

See the experimental branch for the initial test tooling.

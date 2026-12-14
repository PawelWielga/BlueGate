# BlueGate 0.3.0 native preview

Windows 11 x64, self-contained .NET 10 WPF. Extract the complete artifact and start BlueGate.exe. Accept the administrator prompt (needed for PnP). No installed .NET runtime is required. Native SetupAPI is used first; built-in Windows PowerShell is a fallback when native profile changes fail or are not confirmed.

- Enable audio restores profiles disabled by BlueGate. If the headset is not connected, use Windows Bluetooth settings.
- Block audio disables supported Classic Bluetooth MEDIA nodes. The physical Bluetooth link may remain connected; audio endpoints are what BlueGate controls.
- Enable audio re-enables only the previously enabled nodes recorded by BlueGate. Pairing is not intentionally changed.
- The tray uses an original monochrome headphones/Bluetooth glyph and follows the Windows taskbar theme.
- Left-click the tray icon for direct audio toggles. Double-click or select Open BlueGate to open the main window.
- Use only this enables the selected device and blocks other currently detected supported Bluetooth audio devices, including microphones and speakers, after confirmation. This is a one-shot action, not an enforced background policy or a default playback device selector. On failure it attempts to roll back new blocks; check retained recovery records.
- Closing the window hides it in the tray. Exit leaves existing blocks intact.
- Aliases, language and theme are stored in LocalAppData/BlueGate/settings.json.
- The existing PowerShell recovery JSON records under LocalAppData/BlueGate/Recovery are compatible. Do not delete these records until profiles have been restored.
- Autostart is opt-in. Move the EXE into an administrator-protected folder under Program Files before enabling the elevated logon task. Disable it before moving/removing the EXE.

## Acceptance checklist

1. Confirm both headsets appear separately and match their friendly names.
2. Enable audio on one headset and connect it in Windows if necessary. Confirm playback and microphone; the other headset should not be affected.
3. Block audio. Turn the headset off and on and test with a phone; check Windows Bluetooth settings as well as audio.
4. Use Enable audio. Check that pairing is retained and both audio roles function again.
5. Enable and block audio from the tray; verify endpoint availability.
6. Block both, restart Windows, verify they remain blocked; restore both.
7. Test language/theme/alias persistence and exit/reopen.
8. Test optional startup only after copying to a protected location.
9. Test Use only this with both headsets, then switch back; confirm other Bluetooth audio endpoints disappear while wired audio remains unchanged.
10. Test left-click menu and direct toggles while the main window is hidden.

## Limitations

This is an experimental native implementation, not a validated production build. Native PnP persistence needs real hardware testing; active audio endpoint status is not identical to the physical Bluetooth link. Classic Bluetooth audio only; BLE Audio is not supported. Enabling audio removes the block until explicitly blocked again. Physical Bluetooth connection management is not the goal of this preview. No signed installer. The POC remains available as a diagnostic and recovery tool.

API references:
- https://learn.microsoft.com/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_disable_devnode
- https://learn.microsoft.com/windows-hardware/drivers/audio/ksproperty-oneshot-reconnect
- https://learn.microsoft.com/windows-hardware/drivers/audio/kspropsetid-btaudio

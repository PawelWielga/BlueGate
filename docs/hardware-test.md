# Hardware validation (Windows 11)

This experiment disables supported Classic Bluetooth MEDIA nodes, not the radio or pairing. It may fail to prevent the underlying connection. Do not treat successful PnP disablement as proof of manual-only Bluetooth.

## Procedure

1. Pair two headsets and a phone normally. Confirm the headsets work on the PC.
2. Open Windows PowerShell 5.1 and run ` .\tools\BlueGate.ps1 -Action List` (omit the leading space).
3. Identify the target headset by name and ContainerId. If uncertain, do not disable anything.
4. Open Windows PowerShell as administrator and run `.\tools\BlueGate.ps1 -Action Block -ContainerId "<GUID>"`.
5. Power-cycle the target headset and check whether it stays connected to the phone without Windows taking it over. Check Windows Bluetooth settings separately from audio endpoint availability.
6. Verify that the second headset and any Bluetooth keyboard/mouse still work.
7. Run `.\tools\BlueGate.ps1 -Action Restore -ContainerId "<GUID>"` in the same Windows account, elevated.
8. Check that pairing is preserved and the target headset can play and record audio again.
9. Only if steps 5–8 pass, repeat with PC reboot and sleep/resume while blocked, then restore.

## Record

- Windows build, Bluetooth adapter, headset models, Classic/LE Audio mode.
- PnP nodes found and whether blocking succeeds.
- Physical connection, phone audio, Windows audio, pairing, reboot and restoration results.

## Recovery

The script keeps a JSON record under `%LOCALAPPDATA%\BlueGate\Recovery` before disabling any node. Keep the record until Restore succeeds. If the script cannot restore a recorded node, inspect that exact device instance in Device Manager and re-enable it if appropriate. Do not unpair devices or disable the adapter to perform this test.

## Pass criteria

No unsolicited connection or phone audio interruption for the blocked headset; unaffected second headset and other devices; pairing retained; successful restoration. If physical reconnection still occurs, this approach is insufficient and a different backend is needed.

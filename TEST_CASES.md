# IP Ping Monitor test cases

Run the automated cases with:

```powershell
dotnet run --project IPPingMonitor.Tests/IPPingMonitor.Tests.csproj -c Release
```

## Automated cases

| ID | Case | Expected result |
| --- | --- | --- |
| A01 | Receive a successful ping | Status becomes Online; response time and last successful time are recorded. |
| A02 | Fail twice, then a third time with the default threshold | Status stays Online for two failures, then changes to Offline exactly once. |
| A03 | Start with an unreachable IP | Status becomes Offline after three failures and produces one alert transition. |
| A04 | Receive another failed ping after Offline | No second Offline transition occurs. |
| A05 | Receive a success after Offline | Status immediately returns to Online and failure count resets. |
| A06 | Disable a device | Status becomes Paused and its failure count resets. |
| A07 | Save and load JSON configuration | Device, settings, repeat interval, and mute preference round trip. |
| A08 | Save custom WAV and MP3 paths | Paths persist in JSON; original files remain in place without copies. |
| A09 | Ping `127.0.0.1` with the real Windows probe | Probe reports success and a response time. |
| A10 | Run the monitor for multiple cycles | Repeated checks occur without overlapping checks for one IP. |
| A11 | Stop monitoring | No later ping completion is reported. |
| A12 | Monitor 24 IPs at once | At most 16 ping operations run concurrently. |
| A13 | Decode and preview generated WAV and MP3 files through NAudio | Both formats finish playback through `WaveOutEvent`. |
| A14 | Start an offline incident with a one-second repeat interval | One alert plays immediately and another plays at the configured interval. |
| A15 | Stop an active incident | No further alert starts for that IP. |
| A16 | Mute, disable sound, or set volume to zero | No alert playback starts; a later unmute can resume an unresolved incident. |
| A17 | Change the custom sound while an incident is active | The next alert uses the new file without restarting the app. |
| A18 | Start two offline incidents | Each plays through one shared output gate; playback does not overlap. |
| A19 | Select missing, unsupported, or corrupted files | Validation reports a useful error before saving. |
| A20 | Import text and CSV IP lists | Names, IPv4/IPv6, quoted CSV fields, headers, duplicates, and invalid lines are handled. |
| A21 | Import a Word document | IPs in paragraphs and two-column tables are read. |

## Manual Windows UI cases

Use `127.0.0.1` for a reachable IP. For sound transitions, use a test device whose connectivity you can deliberately interrupt and restore.

| ID | Steps | Expected result |
| --- | --- | --- |
| M01 | Add an IP and friendly name; try blank name, invalid IP, and duplicate IP. | Valid entry appears; invalid and duplicate entries are rejected. |
| M02 | Edit the name and IP; disable and re-enable the entry; remove it. | Changes appear immediately, disabled entry shows Paused, and removed entry disappears. |
| M03 | Watch a reachable IP for two cycles. | Green Online indicator, response time, last checked, last success, and counters update. |
| M04 | Make an Online IP fail three times, then keep it unreachable. | The entire IP row turns red and one alert plays on the transition; no sound on each later failed ping when repeat is 0. |
| M05 | Start the app with an unreachable IP. | Offline after three failures; one alert plays immediately. |
| M06 | Restore an Offline IP with recovery sound enabled. | Online on first success; recovery sound plays once. |
| M07 | Set an alert repeat interval, then keep an IP Offline. | Alert repeats no sooner than the configured interval. |
| M08 | Preview custom WAV and MP3 files and save Settings. | Both decode and play; original paths persist after restart and originals are not copied or changed. |
| M09 | Mute from the window and tray; disable sound in Settings. | Monitoring continues and sounds are suppressed; unmute restores sounds. |
| M10 | Change interval, timeout, and failure threshold; enter values outside the allowed ranges. | Valid settings take effect; invalid values are rejected. |
| M11 | Minimize or close the window, restore from tray, then choose Exit. | Monitoring continues while hidden; restore opens the window; Exit ends the process and removes the tray icon. |
| M12 | Restart the app. | Devices, enabled flags, settings, sound paths, and mute preference are restored from local JSON. |
| M13 | Copy only the current EXE from `dist` to a Windows x64 PC without .NET 10 installed. | App launches and creates configuration under the current user's local application data. |
| M14 | Change the volume slider, preview, then save and restart. | Playback volume changes and the selected percentage persists. |
| M15 | Mute Windows output, then trigger an alert or use Preview. | App explains that Windows output is muted and writes a diagnostic to `audio.log`. |
| M16 | Import a text, CSV, or Word list with valid, duplicate, and invalid IPs. | Valid IPs appear, skipped counts are shown, and the imported IPs are monitored on the next cycle. |
| M17 | Restore an Offline IP, then select it while it is Offline. | Its row stays red while Offline and returns to normal after recovery. |
| M18 | Resize the dashboard to its minimum size and maximize it; open Settings at a low screen resolution. | Cards, toolbar, table, and footer remain usable; Settings scrolls without clipping its save controls. |
| M19 | Search for a name or IP, change the status filter, and sort table columns. | Only matching rows appear, sorting changes order, and an offline row remains red when selected. |
| M20 | Open Add IP, Settings, confirmation, and error dialogs. | Typography, spacing, controls, and contrast match the dashboard theme. |

The automated cases were run successfully on the development PC through a real Windows audio output device. Windows output was muted during the run, so physical audibility still requires an unmuted listening check. The remaining manual cases require an interactive Windows session and a controllable test endpoint.

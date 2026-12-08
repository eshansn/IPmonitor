# IP Ping Monitor

A small, independent Windows desktop utility for watching IPv4 or IPv6 addresses. It uses .NET 10 WPF, `System.Net.NetworkInformation.Ping`, local JSON configuration, and NAudio playback for WAV and MP3 alerts. No server or database is needed.

## Use

- Add a single IP with a friendly name, or click **Import IPs** to load a `.txt`, `.csv`, or `.docx` file. The monitor starts when the app opens.
- For import, put one IPv4 or IPv6 address per line, or use `name,IP` / `IP,name`. CSV headers such as `Name,IP address` are allowed. Word documents can use paragraphs or two-column tables. Duplicate addresses and invalid lines are skipped, and the app reports how many it skipped. Imported addresses without a name use the IP as their name.
- An offline IP turns its entire row red after the configured failure threshold; it returns to the normal row color when reachable again.
- The dashboard shows total, online, offline, average response, current availability, monitoring state, and the latest check time. Search by name or IP, filter by status, and click column headings to sort. A warning marks a recent failed check before the configured offline threshold is reached.
- A device becomes **Offline** after three consecutive failures by default. One successful response marks it **Online** again. Change the interval, timeout, and failure threshold in Settings.
- Offline sounds play when a device reaches its failure threshold, including an initially unreachable device. Set a repeat interval in Settings for reminders during a continuing outage. Recovery sounds are optional. Mute is available in the window and tray menu.
- Minimize or close the window to keep monitoring in the system tray. Double-click the tray icon to restore it, or choose **Exit** in its menu to stop monitoring and quit.
- Double-click a device row, or right-click it and choose **View Analytics**, to see historical availability, latency, outages, and events. Use **Back** to return to the dashboard. Monitoring continues while analytics is open.
- Choose a preset or custom date range to update every chart and summary. Search, sort, and page through events, and export the selected range as a summary, event log, or ping CSV.

Configuration is saved to `%LOCALAPPDATA%\IP Ping Monitor\config.json`. Selected WAV and MP3 paths are saved as selected; the original files are not copied or changed, so keep them at those paths. A blank sound path uses a built-in tone generated in the local application data directory. Playback errors and output warnings are recorded in `%LOCALAPPDATA%\IP Ping Monitor\audio.log`. The Settings preview reports when Windows output is muted or its volume is zero.

The WPF interface uses a shared dark theme in `IPPingMonitor.Desktop/Theme.xaml`. Inter and JetBrains Mono are bundled in `IPPingMonitor.Desktop/Assets/Fonts`, with their Open Font License files alongside them. The font files come from the [Inter 4.1 release](https://github.com/rsms/inter/releases/tag/v4.1) and the [JetBrains Mono repository](https://github.com/JetBrains/JetBrainsMono).

Historical pings, status periods, and events are stored in `%LOCALAPPDATA%\IP Ping Monitor\history.db`. Confirmed online and offline periods determine uptime; paused, checking, and time after an unexpected shutdown remain unknown. Settings offer 30, 90, 180, or 365 days of history retention (90 by default), plus separate failure and recovery thresholds.

## Build and test

From the repository root:

```powershell
dotnet build IPPingMonitor.slnx -c Release
dotnet run --project IPPingMonitor.Tests/IPPingMonitor.Tests.csproj -c Release
```

The test runner checks status transitions, configuration storage, text/CSV/Word IP imports, a real loopback ping, continuous polling, cancellation, and the concurrency limit. It also creates real WAV and MP3 files and verifies NAudio decoding and playback, repeat and cancellation behavior, mute, live file changes, and serialized output when a Windows audio device is available.

See [TEST_CASES.md](TEST_CASES.md) for the full automated and manual test checklist.

## Push the source to GitHub

This repository includes the source code, installer script, tests, and documentation. Build output and local editor files are excluded by [`.gitignore`](.gitignore). Run these commands from the repository root after reviewing the files you want to publish:

```powershell
git remote -v
git status --short
git add .
git diff --cached --stat
git diff --cached --check
git commit -m "Initial commit"
git branch -M main
git push -u origin main
```

The `origin` remote is already configured for this checkout. If you initialized the source as a separate Git repository with no `origin` remote, add one before pushing:

```powershell
git remote add origin https://github.com/YOUR-USERNAME/YOUR-REPOSITORY.git
```

If `origin` already exists but points to a different repository, use `git remote set-url origin <repository-url>` instead. Future changes can be pushed with `git add .`, `git commit -m "Describe the change"`, and `git push`. If the remote already contains commits, fetch and integrate them before the first push; do not force-push over existing work.

## Build the Windows installer

Install Inno Setup 6 on the build PC, then run this from the repository root:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\build-release.ps1 -CleanBuildArtifacts
```

The script publishes a self-contained Windows x64 executable, builds the installer from [installer/IP-Ping-Monitor.iss](installer/IP-Ping-Monitor.iss), and places both files in `release/`. The optional `-CleanBuildArtifacts` switch removes generated `bin`, `bin_tests`, and `obj` folders after a successful build. Existing files in `release/` are replaced on each run.

If the executable in `release/` is running, build into a versioned folder instead, for example `-OutputFolder release-1.1.1`.

Copy `release/IP-Ping-Monitor-Setup.exe` to the other Windows x64 PC and run it. The installer adds a Start menu shortcut and offers an optional desktop shortcut. It installs for the current Windows user without requiring the .NET runtime or administrator rights. The app's configuration remains in `%LOCALAPPDATA%\IP Ping Monitor\config.json`; uninstalling the app does not remove that configuration.

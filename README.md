# Window Layout Restorer

A lightweight Windows background utility that saves and restores desktop application window positions after sleep, hibernate, wake, and monitor reconnect events.

This is useful for multi-monitor setups where Windows moves apps back to the laptop screen while external monitors, including USB DisplayLink displays, are still reconnecting.

## Features

- Simple dashboard with live protection status and layout metrics.
- Normal launches open the dashboard while Windows startup remains quiet in the background.
- Launching the app again brings the existing dashboard forward instead of silently exiting.
- Captures visible top-level desktop window positions automatically while the desktop is stable and again before sleep or hibernate.
- Starts restoring about 200 ms after wake and polls rapidly during the first three seconds.
- Waits for saved monitors to reconnect before restoring the layout.
- Restores each monitor independently, so one slow display cannot block windows belonging to displays that are already online.
- Handles delayed monitor reconnects, including DisplayLink-style setups.
- Runs invisibly in the background with no system tray icon or notifications.
- Stores layout and settings locally in the current user profile.
- Uses the current user's Windows Startup Registry key for auto-start.
- Creates no activity log files.
- Batches changed window positions into one coordinated update and temporarily suppresses DWM transitions.
- Uses per-monitor V2 DPI awareness so mixed-scaling desktops share one precise coordinate space.
- Compensates for invisible DWM resize borders and corrects any residual placement drift to within two pixels.
- Scales saved work-area-relative geometry when a display reconnects with a different resolution or DPI.
- Waits for each monitor's bounds and work area to remain stable before moving its windows.
- Leaves already-correct and minimized windows untouched, preventing repeated desktop flicker.
- One-file per-user installer with Windows Installed Apps and Start Menu uninstaller registration.
- Keeps a guarded last-known-good snapshot while the desktop is stable, so hibernate cannot overwrite it with a collapsed single-screen layout.
- Determines a window's monitor from its real screen rectangle, avoiding stale monitor-handle assignments.

## How It Works

Window Layout Restorer runs invisibly in the background. It refreshes a guarded automatic snapshot while the desktop is stable and captures again when Windows reports sleep or hibernate. After wake, it begins checking displays after 200 ms and restores as soon as the saved topology is stable.

Windows that need movement are committed together. Each display must report stable bounds and work-area geometry before its windows move, avoiding intermediate placements while a dock or display driver is still changing resolution. Maximized windows remain maximized when they move, avoiding the visible restore-move-maximize sequence that causes flashing. If hardware takes longer than three seconds to reconnect, the app continues waiting silently and restores once when that hardware becomes available.

Saved positions use work-area-relative coordinates. When a monitor returns with different scaling or resolution, the app proportionally maps the layout to the new work area and keeps the title bar reachable. DWM visible-frame bounds are translated to the outer bounds expected by Windows positioning APIs, followed by a hidden precision correction when an application adjusts its own frame.

Window matching uses process name and window title. When several windows from the same application have exact or overlapping titles, the strongest title match wins and current geometry breaks ties deterministically. Monitor matching prefers stable monitor identifiers where available, then falls back to display name and saved monitor index.

## What Gets Saved

For each visible top-level desktop window, the app stores:

- Process name
- Window title
- Monitor index
- Monitor device name
- Monitor device ID
- Monitor friendly name when Windows exposes one
- Window position and size
- Position relative to the monitor
- Maximized state

Saved files are written to:

```text
%LOCALAPPDATA%\WindowLayoutRestorer\layout.json
%LOCALAPPDATA%\WindowLayoutRestorer\settings.json
%LOCALAPPDATA%\WindowLayoutRestorer\autosave-layout.json
```

## Install and Uninstall

Run `Window Layout Restorer Setup.exe` and select Install. The same EXE installs the application for the current user under:

```text
%LOCALAPPDATA%\Programs\WindowLayoutRestorer
```

No administrator access is required. The installer registers Window Layout Restorer in Windows Installed Apps and creates an Uninstall shortcut in the Start Menu. Both entries use the installed application itself as the uninstaller, so only one setup EXE is distributed.

## Default Behavior

- Starts silently in the background with Windows after installation.
- Uses this per-user Startup Registry key:

```text
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
```

- No main window appears at startup.
- No tray icon or notification is created.
- Automatic capture begins shortly after startup and refreshes while the display topology is stable.
- Automatic restore begins 200 ms after resume, with 200 ms readiness checks during the first three seconds.
- A monitor is restored only after its geometry has remained stable for at least 300 ms.
- A background-startup recovery pass covers long hibernate and Windows Fast Startup sessions where the process is recreated.
- There are no manual capture, delay, retry, tray, notification, or log settings.

## Recommended Use

1. Download and run `Window Layout Restorer Setup.exe`.
2. Select Install; the app starts in the background automatically.
3. Arrange your apps across your monitors normally; capture is automatic.
4. Let the app keep running invisibly in the background.
5. After wake, the app restores during the wake/login interval as soon as the saved displays are ready.

## Build Requirements

This project targets classic .NET Framework WinForms and can be built on Windows without the modern `dotnet` SDK.

Required:

- Windows
- .NET Framework 4.x build tools / compiler
- PowerShell

The build script uses the .NET Framework C# compiler from one of these locations:

```text
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
```

## Build

From PowerShell in the repository root:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\build.ps1
```

The compiled EXE will be created at:

```text
bin\Window Layout Restorer.exe
```

## Project Structure

```text
WindowLayoutRestorer/
├── src/
│   └── WindowLayoutRestorer.cs
├── build.ps1
├── README.md
├── LICENSE
├── CHANGELOG.md
├── CONTRIBUTING.md
└── SECURITY.md
```

## Notes and Limits

- Restores regular visible top-level desktop windows such as browsers, terminals, editors, File Explorer, Burp Suite, and similar apps.
- Apps with changing window titles are matched first by process name and exact title, then by partial title.
- Elevated administrator windows may require running this tool as administrator to move them.
- Some UWP, protected, splash, owner, or tool windows may be skipped intentionally.
- Windows can renumber monitors after hardware changes. The app prefers saved monitor device ID, then unique friendly name, then display name, then saved index.

## Privacy

The app stores only layout and internal settings data under `%LOCALAPPDATA%\WindowLayoutRestorer`. It creates no activity logs, includes no networking code, and sends no layout data anywhere.

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.

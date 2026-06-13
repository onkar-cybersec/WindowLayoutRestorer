# Window Layout Restorer

A lightweight Windows background utility that saves and restores desktop application window positions after sleep, hibernate, wake, and monitor reconnect events.

This is useful for multi-monitor setups where Windows moves apps back to the laptop screen while external monitors, including USB DisplayLink displays, are still reconnecting.

## Features

- Saves visible top-level desktop window positions before sleep or hibernate.
- Automatically restores windows after wake.
- Waits for saved monitors to reconnect before restoring the layout.
- Handles delayed monitor reconnects, including DisplayLink-style setups.
- Supports hidden background mode by default.
- Optional system tray mode for manual save/restore and settings access.
- Stores layout and settings locally in the current user profile.
- Uses the current user's Windows Startup Registry key for auto-start.
- Logs sleep, wake, monitor detection, restore attempts, and errors.

## How It Works

Window Layout Restorer runs quietly in the background. When Windows reports sleep or hibernate, the app captures the current layout of visible top-level application windows. After wake, it waits briefly, checks whether the saved monitors are available, and then restores matching windows to their saved positions.

Window matching uses process name and window title. Monitor matching prefers stable monitor identifiers where available, then falls back to display name and saved monitor index.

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
%LOCALAPPDATA%\WindowLayoutRestorer\WindowLayoutRestorer.log
```

## Default Behavior

- Starts silently with Windows after the app is run once.
- Uses this per-user Startup Registry key:

```text
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
```

- No main window appears at startup.
- No tray icon is shown by default.
- The app does not save a layout at startup.
- It saves the layout only when Windows reports suspend/sleep/hibernate.
- It queues restore automatically after wake when enabled in settings.

## Settings

Open settings from the tray menu when tray mode is enabled. Default settings are:

| Setting | Default |
|---|---:|
| Start with Windows | Enabled |
| Restore after wake | Enabled |
| Show system tray icon | Disabled |
| Wait after wake before restore | 8 seconds |
| Restore retry attempts | 12 |
| Seconds between retries | 5 seconds |
| Show tray notifications | Disabled |

If the tray icon is hidden, open settings from PowerShell:

```powershell
& "C:\Path\To\Window Layout Restorer.exe" --settings
```

To run temporarily with the tray icon visible:

```powershell
& "C:\Path\To\Window Layout Restorer.exe" --show-tray
```

## Recommended Use

1. Download or build `Window Layout Restorer.exe`.
2. Place the EXE in a permanent folder, for example:

```text
C:\Tools\WindowLayoutRestorer\
```

3. Double-click the EXE once.
4. Arrange your apps across your monitors.
5. Let the app keep running in the background.
6. When the computer sleeps or hibernates, the app saves the current layout.
7. After wake, wait for monitors to reconnect; the app restores automatically.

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

The app stores layout, settings, and logs locally under `%LOCALAPPDATA%\WindowLayoutRestorer`. It does not include networking code and does not send layout data anywhere.

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.

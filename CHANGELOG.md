# Changelog

All notable changes to this project will be documented in this file.

## 2.4.1 - 2026-08-12

### Added

- Added a subtle `Built by Onkar` credit and clickable `GitHub: onkar-cybersec` profile link beneath the dashboard branding.

## 2.4.0 - 2026-08-12

### Changed

- Enabled per-monitor V2 DPI awareness before WinForms initializes for consistent coordinates on mixed-scaling desktops.
- Saved layouts now include monitor work areas and work-area-relative window positions.
- Window geometry scales proportionally when a monitor reconnects at a different resolution or DPI, while keeping title bars reachable.
- Restore waits until each target monitor's bounds and work area have remained stable for 300 ms.
- Same-process window matching now ranks overlapping titles and uses monitor/geometry proximity to resolve ties deterministically.
- Layout snapshots are replaced atomically to prevent partially updated JSON files.

### Fixed

- Corrected small repeated placement offsets caused by passing DWM visible-frame bounds directly to `SetWindowPos`, which expects outer window bounds.
- Added a transition-hidden correction pass with a two-pixel tolerance for apps that adjust their non-client frame during movement.
- Failed deferred positioning batches now fall back reliably to individual window updates.

## 2.3.1 - 2026-08-08

### Fixed

- Restore no longer waits for the slowest saved display before moving every window.
- Windows are restored independently as each target monitor reconnects after hibernate.
- Monitor matching now falls back to the full topology's unique friendly name, display name, and spatial index when a driver regenerates its hardware instance ID.
- Background startup now queues a recovery restore, covering long hibernate and Windows Fast Startup cases where the utility process is recreated instead of resumed.
- Already-restored displays remain untouched while retries continue only for windows on monitors that are still unavailable.

## 2.3.0 - 2026-08-08

### Changed

- Restore now starts 200 ms after resume and checks readiness every 200 ms during the first three seconds.
- Display topology notifications are coalesced for 250 ms before any window is moved.
- Changed windows are committed as one deferred batch with DWM transitions temporarily disabled.
- Maximized windows move without the visible restore-move-maximize animation whenever their state is already correct.
- Layout capture is fully automatic; manual Capture/Save controls and timing controls were removed.
- The application always runs silently at Windows startup with no tray icon or notifications.
- File logging and the dashboard activity/log interface were removed; older log files are cleaned up on launch.
- Minimized windows are excluded from capture so a restore never forces them open.

### Fixed

- Unlock now triggers an immediate idempotent restore pass, covering applications that remain cloaked until sign-in completes.
- Fast retries move only windows that are not already in the saved layout.

## 2.2.0 - 2026-08-01

### Fixed

- Fixed hibernate restores sending windows to the primary display because a stale monitor handle produced invalid relative coordinates.
- Windows are now assigned to the display containing the largest portion of their actual rectangle.
- Added a guarded last-known-good automatic layout captured while the desktop is stable and on session lock.
- Degraded suspend snapshots no longer overwrite a better multi-monitor layout.
- The desktop `Program Manager` shell window is no longer saved as an application window.

### Changed

- A manually saved layout is protected and takes priority over automatic snapshots.
- Restore logs now identify whether the manual or automatic layout was used.

## 2.1.0 - 2026-08-01

### Added

- Added a one-file per-user installer and uninstaller flow.
- Added Windows Installed Apps registration, Start Menu shortcuts, an optional Desktop shortcut, and a custom application icon.
- Added automatic background startup after installation.

### Fixed

- Tray icon visibility now updates immediately after saving Settings.
- Uninstall signals the background process to exit before removing installed files.

## 2.0.0 - 2026-07-31

### Changed

- Added a professional overview dashboard with protection status, layout statistics, quick actions, and recent activity.
- Added polished settings and tray navigation.
- Normal launches now show the dashboard; startup launches remain background-only.
- A second launch now activates the existing instance.
- Fixed repeated restore retries unmaximizing and maximizing already-correct windows, which caused prolonged flicker.
- Added position and state tolerance so restore operations are idempotent.

## 1.0.0 - 2026-06-13

### Added

- Initial public GitHub-ready release.
- Background window layout save/restore support.
- Sleep, hibernate, wake, and display-change handling.
- Optional tray menu with manual save, restore, settings, and exit actions.
- Local JSON settings and layout storage.
- Local troubleshooting log file.
- PowerShell build script for classic .NET Framework WinForms.

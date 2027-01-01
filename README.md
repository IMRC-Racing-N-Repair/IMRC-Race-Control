# IMRC Race Control

Windows race scoring software by IMRC Racing N Repair.

## Installation and updates

Use **0.16.18 or later** for the protected data location. Download **RaceControl-Installer.exe only** from a published GitHub release; it installs the runtime and all required program files. If you installed 0.16.17, close the old app and run the new RaceControl-Installer.exe once before uninstalling anything. Installed copies check for stable updates after launch; updates can also be checked manually in **Settings → Application → Check for updates**. Race and practice sessions block application updates.

This release is unsigned; Windows may show an unknown publisher or app reputation warning. No paid code-signing service is configured.

For complete release and installer instructions, see [GITHUB_RELEASES.md](GITHUB_RELEASES.md). Release history is kept in [CHANGELOG.md](CHANGELOG.md).

Application update checks and database backup/restore tools are in **Settings → Application**.

## Minimum-PC validation target

Windows 10 (22H2, 64-bit), 4 GB RAM and a mechanical hard drive. The 0.17.32 CI regression exercises a populated LiveTime import on a file-backed database with a 1 GiB managed-heap limit. This is a conservative application-memory test, not a measurement on Windows 10 or a mechanical drive. Physical validation with the affected backup is required before claiming this configuration is supported for very large databases.

## Development

Requires Windows and the .NET 10 SDK for interactive development.

```powershell
dotnet build src/IMRCRaceControl.App/IMRCRaceControl.App.csproj
dotnet run --project src/IMRCRaceControl.App/IMRCRaceControl.App.csproj
```

## Features

- Race-day event, qualifying, heat and main lineup management.
- Decoder and manual passing support, lap timing, results and Series scoring.
- Practice session statistics and history.
- Spectator pop-out and local browser webcast with shared display preferences.
- Adjustable race audio, themes, driver display zoom and NEXT UP scrolling.

From 0.17.34, the standard install uses one parent:
```
%LOCALAPPDATA%\IMRC Racing N Repair\Race Control
  Program\ (Velopack-managed application)
  Data\
    RaceControl.db (live)
    Backups\RaceControl-Previous.db (rolling previous)
  Logs\ (diagnostics, decoder, installer and managed updater logs)
```
Run RaceControl-Installer.exe once with Race Control closed to move an older default installation, including a same-version install after an automatic update. No uninstall or data reset is required. Windows shortcuts and other platform-managed update resources are not application data. Explicit custom install locations are preserved. Only recognized app-managed database backups are pruned; files the user exported independently are not deleted.


## Optional seeding

[Set up seeding rounds and review the Q1 order](docs/SEEDING.md).

## Pre-race announcements

[Set up timed calls, warm-up and the optional automatic start](docs/PRE-RACE.md).

## Combined qualifying

[Choose how many qualifying rounds count toward the combined result](docs/QUALIFYING.md).

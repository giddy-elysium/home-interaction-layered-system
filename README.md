# PC Health

A Windows desktop app that keeps a PC clean, up to date, and watched for drive and performance problems.
It explains everything in plain English, previews before it changes anything, and logs every action.

- **Platform:** Windows 10/11, x64
- **Stack:** C# / .NET 10, WPF (Fluent theme), SQLite
- **Repository:** `F:\src\home-interaction-layered-system` (git, branch `main`, no remote)
- **Status:** Phases 1–3 are done (dashboard, drive health, space and cleanup). See [Roadmap](#roadmap).

---

## Contents

1. [Prerequisites](#prerequisites)
2. [Quick start](#quick-start)
3. [Build](#build)
4. [Test](#test)
5. [Run](#run)
6. [Publish a standalone copy](#publish-a-standalone-copy)
7. [Solution layout](#solution-layout)
8. [How elevation works](#how-elevation-works)
9. [Data, logs and where things live](#data-logs-and-where-things-live)
10. [Safety rules](#safety-rules)
11. [Troubleshooting](#troubleshooting)
12. [Roadmap](#roadmap)

---

## Prerequisites

| Need | Version | Check | Notes |
|---|---|---|---|
| Windows | 10 or 11, x64 | `winver` | WPF and the WMI storage APIs are Windows-only. |
| .NET SDK | **10.0.x** (built with 10.0.404) | `dotnet --version` | Includes the Windows Desktop targets. Download from https://dotnet.microsoft.com/download/dotnet/10.0 |
| Git | any recent | `git --version` | Only for source control. |

**No admin rights are needed** to build, test or run. Admin is only needed for the actions that ask for it at run time (see [How elevation works](#how-elevation-works)).

On a machine that only **runs** a published copy (not builds it), install the **.NET 10 Desktop Runtime (x64)** instead of the SDK.

NuGet packages are restored automatically on first build (internet access is needed for that one step only):

| Package | Version | Used by |
|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | App (MVVM) |
| Microsoft.Data.Sqlite | 10.0.16 | Data (history and activity log) |
| System.Management | 10.0.16 | Platform (WMI) |
| System.Diagnostics.PerformanceCounter | 10.0.16 | Platform (CPU/disk/GPU counters) |
| xunit, Microsoft.NET.Test.Sdk, coverlet | see test `.csproj` | Tests |

> The .NET packages are pinned to `10.0.16` on purpose. Don't let them float to 11.x.

---

## Quick start

From a PowerShell or Command Prompt window:

```powershell
cd F:\src\home-interaction-layered-system
dotnet build PCHealth.slnx
dotnet test  PCHealth.slnx
dotnet run --project src\PCHealth.App
```

Expected result: the build prints `0 Warning(s)  0 Error(s)`, the tests report all passed (195 tests at the end of Phase 3), and the PC Health window opens on the Dashboard.

---

## Build

```powershell
# Debug (default)
dotnet build PCHealth.slnx

# Release
dotnet build PCHealth.slnx -c Release

# Clean rebuild (use this if a build behaves strangely)
dotnet clean PCHealth.slnx
dotnet build PCHealth.slnx --no-incremental
```

Output of the app:

| Configuration | Folder |
|---|---|
| Debug | `src\PCHealth.App\bin\Debug\net10.0-windows\` |
| Release | `src\PCHealth.App\bin\Release\net10.0-windows\` |

That folder contains **both** `PCHealth.exe` (the app) and `PCHealth.Helper.exe` (the admin helper). The app project references the helper project, so the helper is always built and copied next to the app.

**Close the app before building.** A running `PCHealth.exe` locks its DLLs, and the build then fails with `MSB3026/MSB3027 ... being used by another process`.

---

## Test

```powershell
# All tests
dotnet test PCHealth.slnx

# One project
dotnet test tests\PCHealth.Core.Tests

# One test class or test, by name
dotnet test tests\PCHealth.Core.Tests --filter "FullyQualifiedName~CleanupTests"
dotnet test tests\PCHealth.Core.Tests --filter "Name=MyPc_HibernationIsTheBigWin_AndWarnsBecauseCIsTight"

# Results file for a pipeline (TRX)
dotnet test PCHealth.slnx --logger "trx;LogFileName=results.trx" --results-directory TestResults
```

| Project | What it covers | Needs |
|---|---|---|
| `PCHealth.Core.Tests` | All rules and parsers with mock data, including a fixture of the owner's real 4-drive layout (`Fixtures\MyPcLayout.cs`): space thresholds, SMART/NVMe parsing, health scoring, placement advice, cleanup catalog and path guard, tool output, system-file advice. | Nothing (pure logic) |
| `PCHealth.Data.Tests` | SQLite history and activity log, including the schema v1 → v2 upgrade. | Writes to `%TEMP%`, cleaned up afterwards |
| `PCHealth.Platform.Tests` | The file cleaner on real files in `%TEMP%`: age rules, in-use files, read-only files, and **a junction that must never be followed**. | Windows (`mklink /J`, no admin) |

No test needs admin rights, a network connection, or changes anything outside `%TEMP%`.

---

## Run

```powershell
# From source
dotnet run --project src\PCHealth.App

# Or start the built exe directly
src\PCHealth.App\bin\Debug\net10.0-windows\PCHealth.exe
```

The app runs as a **normal user** (its manifest is `asInvoker`). Screens:

| Screen | What it does | Changes anything? |
|---|---|---|
| Dashboard | Overall status, top 3 recommendations, drive cards, live CPU/RAM/disk/GPU. | No |
| Drive health | SMART/NVMe health, temperature trend, TRIM and Optimize schedule, where Windows lives. Buttons for Retrim / Analyze / Optimize / Check for errors / Repair at restart. | Only the buttons, after a confirmation (admin) |
| Space & cleanup | Cleanup with preview, "What's using space" scanner, hibernation/pagefile options, "move this off C:" guides. | Only after preview + confirmation |
| Activity | History of every action: what, when, result, space freed. | No |

To stop the app, close the window. To stop it from a script, stop it by process ID:

```powershell
Get-Process PCHealth | Select-Object Id, StartTime
Stop-Process -Id <id>
```

---

## Publish a standalone copy

```powershell
dotnet publish src\PCHealth.App -c Release -o publish
```

Then run `publish\PCHealth.exe`. Verify the folder contains at least:

```
PCHealth.exe
PCHealth.dll
PCHealth.Helper.exe      <- required for every admin feature
PCHealth.Helper.dll
PCHealth.Core.dll  PCHealth.Platform.dll  PCHealth.Data.dll
runtimes\                <- native SQLite
```

Copy the **whole folder**, never only `PCHealth.exe`. The helper refuses to work unless it sits in the same folder as `PCHealth.exe` (a security check, see below). The target PC needs the .NET 10 Desktop Runtime (x64). The `publish\` folder is git-ignored.

An installer comes in Phase 6.

---

## Solution layout

```
PCHealth.slnx
Directory.Build.props        shared settings: nullable, latest C#, version 0.1.0
BUILD_PROMPT.md              the original product brief and phase plan
src/
  PCHealth.Core/             net10.0         pure logic, no Windows calls: models, rules, parsers,
                                             cleanup catalog + PathGuard, helper protocol
  PCHealth.Platform/         net10.0-windows Windows access: WMI, drive IOCTLs, perf counters,
                                             file cleaner, folder scanner, defrag/chkdsk/powercfg/DISM
  PCHealth.Data/             net10.0         SQLite: schema migrations, health history, activity log
  PCHealth.Helper/           net10.0-windows the elevated helper (requireAdministrator manifest)
  PCHealth.App/              net10.0-windows WPF app, AssemblyName "PCHealth" (asInvoker manifest)
tests/
  PCHealth.Core.Tests/
  PCHealth.Data.Tests/
  PCHealth.Platform.Tests/
```

Dependency direction: `App → Platform, Data, Core (and Helper, for copying)`, `Helper → Platform → Core`, `Data → Core`. Core depends on nothing, so all decision logic is testable without Windows.

---

## How elevation works

PC Health itself never runs as administrator. When an action needs admin rights (for example measuring system folders, retrim, chkdsk, hibernation, pagefile, reading full SATA SMART data):

1. The app explains in a dialog **why** permission is needed. If you say No, nothing happens and the attempt is logged as Cancelled.
2. The app starts `PCHealth.Helper.exe session --pipe PCHealth-<random GUID>` through the Windows UAC prompt.
3. The helper connects back over that named pipe. Both sides verify each other:
   - the app checks that the connecting process ID is the helper it just started;
   - the helper checks that the pipe belongs to `PCHealth.exe` **in its own folder**.
4. Requests are JSON lines. The helper only runs an allow-listed set of commands (`HelperProtocol.AllowedCommands` in Core) and re-validates every argument itself.
5. Before any Windows configuration change (hibernation, pagefile, Windows Update cleanup, Windows.old) the helper **creates a System Restore point first**, and stops if it can't make one unless you confirm.
6. The helper stays open for up to **10 idle minutes**, so a batch of steps asks once, then exits. It also exits when the app closes.

If the helper is missing from the folder, admin features show "The helper program (PCHealth.Helper.exe) is missing" and everything else keeps working.

---

## Data, logs and where things live

| What | Where |
|---|---|
| Database (health history + activity log) | `%LOCALAPPDATA%\PCHealth\pchealth.db` (SQLite) |
| Schema version | `PRAGMA user_version` (currently **2**). Migrations in `src\PCHealth.Data\Database.cs` run automatically at start-up, in order. |
| Settings | Built-in defaults until the Settings screen (Phase 6). |

Inspect the activity log by hand (any SQLite client):

```sql
SELECT datetime(at_unix_ms/1000, 'unixepoch', 'localtime') AS at, area, action, result, bytes_freed, details
FROM activity ORDER BY at_unix_ms DESC LIMIT 50;
-- result: 0 Succeeded, 1 PartlyDone, 2 Failed, 3 Cancelled
```

To reset all history, close the app and delete `%LOCALAPPDATA%\PCHealth\pchealth.db`. It is recreated empty at the next start.

**Network:** the app makes no network calls. Later phases will talk only to Windows Update, winget and Microsoft Defender. No telemetry.

---

## Safety rules

These are product requirements, enforced in code and covered by tests:

1. Nothing destructive runs without a preview and a confirmation. Cleanup removes only the files the preview listed.
2. A System Restore point is created before any system-level change.
3. User files (Documents, Desktop, Downloads, Pictures, Videos, Music, OneDrive, etc.) are never deleted. `PathGuard` blocks them, and System32/SysWOW64/WinSxS, even if a rule were wrong. Junctions and symbolic links are never followed.
4. Partitioning, cloning and moving Windows are never automated, only explained.
5. Every action is logged to Activity (what, when, result, bytes freed).
6. No telemetry. No network calls except Windows Update, winget and Defender.

---

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| Build fails with `MSB3026` / `MSB3027` "used by another process" | `PCHealth.exe` (or the helper) is still running | Close the app or `Stop-Process -Id <id>`, then build again |
| `NETSDK1045` / target framework not supported | .NET 10 SDK missing | Install the .NET 10 SDK; check `dotnet --list-sdks` |
| Restore pulls `11.x` package versions | A package was added without a version | Pin to `10.0.16` in the `.csproj` |
| Admin action says the helper is missing | Only `PCHealth.exe` was copied | Copy the whole build/publish folder |
| Admin action says "Not run: permission wasn't given" | UAC prompt answered No | Expected. Nothing changed; it's logged as Cancelled |
| "No restore point could be made" | System Protection is off for C: | Turn it on: Start → "Create a restore point" → select C: → Configure. Or confirm to go ahead without one |
| SATA drives show "Not checked yet" | Windows only gives SATA SMART data to admin programs | Drive health → "Read full SMART data" |
| Scan shows fewer GB than "used space" | Private system folders and `C:\Windows\WinSxS` aren't counted | Expected; the scan screen explains this |
| App window opens then shows "Something went wrong" | Unexpected error | Note the message and check the Activity screen for the last action |

---

## Roadmap

| Phase | Scope | Status |
|---|---|---|
| 1 | Foundation and dashboard | Done |
| 2 | Drive health (SMART/NVMe, history, TRIM, placement advice) | Done |
| 3 | Space analyser, safe cleanup, hibernation/pagefile, drive maintenance tools, Activity log | Done |
| 4 | Updates (Windows Update, winget, drivers/firmware hints) and performance (startup apps, services, live trends) | Next |
| 5 | Background monitoring, alerts, tray icon, scheduling | Planned |
| 6 | Settings, theme, installer, final docs | Planned |

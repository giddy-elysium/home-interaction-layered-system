# Build Prompt: "PC Health" — Windows maintenance & monitoring app

Paste everything below the line into Claude Code, run from the project home folder.

**Project home:** `F:\src\home-interaction-layered-system` (git repository, branch `main`). All source, tests, docs, and build output live here. Nothing project-related goes in `C:\Users\desmo\PCHealth`, which is superseded.

---

Build me a Windows desktop app called **PC Health** that keeps my PC clean, up to date, and monitored for drive problems and performance issues. Build it in phases (below), and stop after each phase so I can run it and confirm before moving on.

## My machine (detected 2026-12-12)
- Windows 11 Home, AMD Ryzen 7 5700X, 64 GB RAM, ASUS board
- .NET SDKs installed: 8.0 and 10.0
- Drives:
  | Letter | Physical disk | Type | Size | Free at detection | Role |
  |---|---|---|---|---|---|
  | C: | SATA3 240GB SSD (disk 1) | SATA SSD | 223 GB | 14.7 GB | **Boot / Windows** |
  | D: | SATA3 240GB SSD (disk 2) | SATA SSD | 224 GB | 26.6 GB | Data |
  | E: | Samsung SSD 980 1TB (disk 3) | NVMe SSD | 932 GB | 743 GB | Data (fastest drive) |
  | F: | Seagate ST4000VN008 IronWolf (disk 0) | HDD | 3.7 TB | 2.6 TB | Bulk storage |

Never hard-code these values. Detect drives at runtime. The table is here so you understand my setup and can test against it.

## Tech stack
- C# / .NET 10, **WinUI 3** (Windows App SDK) or WPF if WinUI packaging causes trouble. Pick one and tell me why.
- Data sources: WMI/CIM (`MSFT_PhysicalDisk`, `MSFT_StorageReliabilityCounter`, `Win32_Volume`, `Win32_PerfFormattedData_*`), Windows Event Log, `PerformanceCounter`, and `defrag.exe` / `winget` / `DISM` / `sfc` where needed.
- Local storage: SQLite for metric history and logs.
- Runs as a normal user. Ask for admin (UAC) only for specific actions that need it, and say why when prompting. Use a separate elevated helper process; don't run the whole app as admin.
- System tray icon with a background monitor that can start with Windows (user setting, off by default).

## Safety rules (non-negotiable)
1. **Nothing destructive runs without a preview and confirmation.** Every cleanup shows what will be deleted and its size first.
2. Create a **System Restore point** before any system-level change (services, startup items, registry, updates).
3. Never delete user files (Documents, Desktop, Downloads, Pictures, etc.). Cleanup covers only known-safe caches and temp locations.
4. Never automate partitioning, cloning, or OS migration. Explain and recommend those; don't do them.
5. Log every action (what, when, result, bytes freed) to an "Activity" history view.
6. No telemetry and no network calls except Windows Update, winget, and the Microsoft Defender APIs.

## Features

### 1. Dashboard (home screen)
- One card per volume: label, letter, physical disk, media type (NVMe/SATA SSD/HDD), used/free bar, health status, and temperature if available.
- Boot drive clearly marked, with a free-space target: **warn below 15% or 25 GB free, critical below 10%** (thresholds configurable).
- Overall health score (Good / Needs attention / Problem) and a short list of the top 3 recommended actions.
- Live CPU, RAM, disk activity, and GPU usage sparklines.

### 2. Drive health (my main concern)
- SMART / reliability data per disk: temperature, wear % (SSDs), power-on hours, read/write errors, reallocated sectors (HDD), and unsafe shutdowns.
- Trend history in SQLite so I can see wear and temperature over weeks. Alert on any change in error counts.
- Per-drive maintenance done the correct way for its type:
  - **SSD/NVMe:** check TRIM is enabled (`fsutil behavior query DisableDeleteNotify`), run retrim (`defrag X: /L`). **Never defragment SSDs.**
  - **HDD (F:):** fragmentation analysis and optimize (`defrag F: /O`) on a schedule.
  - Check that Windows' built-in "Optimize Drives" schedule is on.
- File system check: run `chkdsk X: /scan` (online, read-only) and show results. Offer `/f` only as a scheduled-at-reboot option with clear explanation.
- **Placement advisor:** detect when the boot drive is slower or smaller than another installed drive (true on my PC: C: is a 240 GB SATA SSD while a 1 TB NVMe sits mostly empty). Explain the benefit and link to a step-by-step guide for cloning or migrating, but don't perform it.

### 3. Space analyzer & cleanup
- Treemap or sorted list of the largest folders and files per drive (fast scan, cancellable).
- Safe cleanup categories, each with a size preview and checkbox:
  - Windows temp and user temp
  - Windows Update cleanup (`DISM /Online /Cleanup-Image /StartComponentCleanup`)
  - Delivery Optimization cache
  - Recycle Bin (per drive)
  - Browser caches (Edge/Chrome/Firefox, cache only, never passwords, cookies, or history unless I opt in)
  - Thumbnail cache, crash dumps, old Windows error reports
  - `Windows.old` if present (warn that it removes the rollback option)
- Report on hibernation file size (`hiberfil.sys`) and pagefile location/size, with an option to move the pagefile off C: and an explanation.
- "Move this off C:" suggestions: large folders on C: (game libraries, Downloads, Videos) with guidance on relocating them to E: or F:.

### 4. Updates
- Windows Update status: pending updates, last install date, failed updates, and whether a reboot is pending.
- App updates via `winget upgrade`: list them, let me pick which to update, and show progress.
- Driver and firmware hints: show GPU driver version and age, and Samsung NVMe firmware version, with a link to check for updates.
- Defender status: definitions age, last scan, and a button to run a quick scan.

### 5. Performance
- Startup apps with impact rating (enable/disable, reversible).
- Top processes by CPU, RAM, and disk over time (not just a snapshot) to catch background hogs.
- Power plan check (recommend Balanced or High Performance for a desktop).
- Boot time trend from Event Log (Event ID 100, Diagnostics-Performance).
- RAM: flag sustained high usage or memory leaks (process growing steadily).

### 6. Issue monitoring & alerts
- Watch Event Log for disk errors (`disk`, `Ntfs`, `stornvme`, `storahci` sources), unexpected shutdowns (Kernel-Power 41), BSODs (BugCheck), and failed updates.
- Windows toast notifications for: low space on any drive, SMART warning, drive temperature too high, disk error events, critical update pending.
- Run `sfc /scannow` and `DISM /RestoreHealth` on demand (elevated) and show the results in plain English.

### 7. Scheduling
- Built-in schedule (via Windows Task Scheduler, so it runs even when the app is closed):
  - Daily: health snapshot and space check
  - Weekly: safe cleanup (preview-only by default; auto-apply only if I opt in), SSD retrim, winget check
  - Monthly: HDD optimize, `chkdsk /scan` on all volumes, report summary
- A weekly report screen: space trend per drive, health changes, actions taken.

## Phases (stop after each for my review)
1. **Foundation + Dashboard:** project setup, drive detection, volume cards, boot-drive space warning, live perf sparklines. Read-only.
2. **Drive health:** SMART/reliability data, history in SQLite, TRIM check, placement advisor.
3. **Space analyzer + cleanup:** scan, preview, safe cleanup with restore point and activity log.
4. **Updates + performance:** Windows Update, winget, Defender, startup apps, process trends.
5. **Monitoring, alerts, tray, scheduling.**
6. **Polish:** settings page, light/dark theme, installer (MSIX or self-contained exe), README.

## Quality bar
- Unit-test the logic layer (threshold rules, health scoring, cleanup size calculation) with mock data, including my 4-drive layout.
- Every action that needs admin must degrade gracefully when not elevated.
- Plain-English explanations everywhere: each warning says what it means and what to do.
- Before starting Phase 1, show me the project structure and a UI wireframe (ASCII is fine).

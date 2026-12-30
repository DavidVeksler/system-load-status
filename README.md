# System Load: CPU, GPU and AI agent monitor

System Load is a Windows 11 desktop app that shows CPU, AMD Radeon and NVIDIA GeForce load, VRAM, temperature and power in one window. It also totals the CPU, GPU, VRAM and RAM used by each AI coding agent, such as Claude Code, Codex, GitHub Copilot and Cursor, including the processes it started. It is written in C# and WPF on .NET 11, with no NuGet packages and no administrator rights.

![System Load on Windows 11: temperatures, Ryzen 9 5950X, Radeon AI PRO R9700 and GeForce RTX 3060 cards with load graphs and VRAM, and a table of CPU, GPU and RAM use per AI coding agent](docs/images/system-load-windows-gpu-monitor.webp)

## macOS

**System Load for macOS** is a native Apple silicon app for macOS 14 or later. Open **System Load.app** in Finder to start it. A built app runs on Apple silicon without Xcode, .NET, or administrator access.

To build the app from source, install Xcode 16 or later or the corresponding Command Line Tools, then run:

```bash
git clone https://github.com/DavidVeksler/system-load-status.git
cd system-load-status
./scripts/run-mac.sh
```

The launcher builds and opens `publish/System Load.app`. The dashboard shows total and per-core CPU load, Apple GPU activity, unified memory, storage, network traffic, battery and macOS thermal state. It includes sortable Agents, Processes, Dev Servers, Repositories and Worktrees panes. [macOS sensor and attribution details](docs/macos.md)

## Windows features

- **CPU monitor:** total load, per-thread bars grouped by CCD, temperature, package power and clock.
- **AMD and NVIDIA GPU monitor:** core load, video and copy engines, VRAM, temperature, power, clock, fan speed and five minutes of history for each card.
- **AI agent resource usage:** CPU, GPU, VRAM, RAM and I/O for each agent and everything it launched, with its status. Each Claude Code session has its own row.
- **Per-process GPU usage and VRAM:** separate columns for each GPU, plus the script or file that `python`, `node` and `ffmpeg` are working on.
- **Memory, storage and network:** physical RAM, commit charge, WSL2 and Docker memory, free space and activity for each drive, and traffic for each physical adapter.
- **Temperatures and alerts:** CPU, liquid cooler, GPU and drive temperatures with warning limits, and an alert row for anything over its limit.
- **Dev servers** shows TCP listeners with the owning process, PID, working folder and process uptime. It refreshes every five seconds while visible. The default filter uses common runtimes, development ports and folders under Projects. **Show all listeners** includes other services. Localhost links guess HTTP or HTTPS by port without probing the service.
- **Git repositories** checks primary repositories directly under `%USERPROFILE%\Projects` one at a time. It shows the current branch, latest commit, local changes and divergence from locally cached upstream refs. **Stale** counts other local branches whose latest commit is older than 90 days. Hover for up to 20 names. The pane reuses results for five minutes when reopened. **Refresh** runs a new scan.
- **Git worktrees:** shows linked checkouts for repositories directly under `%USERPROFILE%\Projects`, including checkouts stored elsewhere. Changed worktrees appear first. Click a row to open its folder. The pane checks once a minute while open using Git on PATH. Ahead and behind counts use local upstream refs without fetching.
- **Home network:** internet reachability, and UniFi access point, radio and client status.

Click a column header in any detail pane to sort, then click again to reverse the order. Each table keeps its order across refreshes.

In Worktrees, **Last active** estimates the latest write to the checkout’s HEAD, HEAD reflog, index, or a changed or untracked file. **Unmerged** counts commits absent from the primary checkout’s current history, including on detached worktrees. Hover over the count to see the comparison commit. Squash merges can leave a positive count. Before removing an old, clean, unlocked worktree with zero unmerged commits, check for ignored files and active jobs.

**Measure sizes** totals logical file lengths in each linked worktree, including ignored files. It skips reparse points, pauses between batches and stops when you leave the tab. A ≥ sign indicates an incomplete measurement. Sizes stay cached through Git refreshes until measured again. Hard links and compression can make reclaimed space differ.

**GPU engines** show driver core activity alongside the Windows 3D, compute (Radeon), video and copy counters. The percentages overlap. NVIDIA includes CUDA use in Core. CPU and GPU utilization turns amber at 90% and red at 98%. Temperature, memory and disk readings use the limits in MachineProfile or the drive's own thresholds.

## Windows hardware support

The app is built for one PC: Ryzen 9 5950X, Radeon AI PRO R9700, GeForce RTX 3060 and an NZXT Kraken cooler. It does not detect other hardware automatically. To adapt it, start with the names, limits and CPU layout in [`MachineProfile.cs`](src/SystemLoad/MachineProfile.cs). The Radeon and GeForce sensor code is in [`VendorGpu.cs`](src/SystemLoad/Sensors/VendorGpu.cs), and has been tested only on these two cards.

## Install and run on Windows

There is no prebuilt download. You need 64-bit Windows, the [.NET 11 SDK](https://dotnet.microsoft.com/download), [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) and current AMD and NVIDIA drivers.

```powershell
git clone https://github.com/DavidVeksler/system-load-status.git
cd system-load-status
pwsh -File scripts/run.ps1
```

CPU temperature and power need [MSI Afterburner](https://www.msi.com/Landing/afterburner/graphics-cards) running. The Home network pane needs a UniFi controller and its own [configuration](docs/sensors.md#home-network).

## Windows common questions

### How do I see how much CPU, GPU and RAM Claude Code uses?

Open the **Agents** tab. Each Claude Code session is listed with the total for its whole process tree, including background jobs that outlive the shell that started them. Work inside WSL2 or Docker is shown as one figure, because Windows cannot split it by agent.

### Which other AI coding agents does it recognize?

Codex, ChatGPT, GitHub Copilot, Microsoft Copilot, Cursor, Windsurf, Gemini and OpenCode. [How processes are assigned to agents](docs/agents.md) explains the rules.

### Can it monitor AMD and NVIDIA GPUs at the same time?

Yes. It reads the Radeon through AMD's ADL library and the GeForce through NVIDIA's NVML, both installed with the drivers. Windows performance counters supply load and VRAM per process.

### Why can GPU usage differ from Task Manager?

The GPU cards show core load from the driver. During testing, Windows reported the R9700's 3D engine at 100% while the card drew 4 W at 0 MHz. The per-process columns still use the Windows counters. See the [sensor findings](docs/sensors.md#findings-2026-12-27).

### Does it need administrator rights or read command lines?

It runs without elevation. It reads command lines to name the script or file in use, and never displays a full command line, because arguments can contain secrets.

## Documentation

- [Sensor sources](docs/sensors.md): the Windows API or driver library behind each reading.
- [AI agent process tracking](docs/agents.md): attribution rules, status, limits and privacy.
- [AGENTS.md](AGENTS.md): developer commands and project rules.

## License

[MIT](LICENSE)

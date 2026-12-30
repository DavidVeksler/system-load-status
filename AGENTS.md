# AGENTS.md

| Task | Read this |
|---|---|
| Learn where a Windows reading comes from, or why | [docs/sensors.md](docs/sensors.md) |
| Build or change the macOS app | [docs/macos.md](docs/macos.md) |
| Learn how processes are assigned to agents, or add an agent | [docs/agents.md](docs/agents.md) |
| Change hardware, limits or alert thresholds | `src/SystemLoad/MachineProfile.cs` |
| Change home network addresses, limits or poll intervals | `HomeNetworkProfile` in `src/SystemLoad/Sensors/HomeNetwork.cs` |
| Change which apps the "Open in" menus launch | `src/SystemLoad/Tools.cs` |
| Add a detail pane | a `TabItem` in `MainWindow.xaml`, with its content in a UserControl under `src/SystemLoad/Ui/` |
| Website, content, marketing docs | N/A (local desktop tool) |

## Commands

- `scripts/run-mac.sh`: build and open the Apple silicon app. Use `scripts/verify-mac.sh` for the macOS sensor smoke check.
- `scripts/run.ps1`: publish to `publish/` and start. Close a running copy first, because Windows locks its files.
- `scripts/verify.ps1`: build, take one reading, compare with `nvidia-smi` and MSI Afterburner. The pre-push hook runs it (`git config core.hooksPath .githooks`).
- `SystemLoad.exe --dump out.json [seconds]`: one reading, raw Radeon sensors and per-stage timings.
- `SystemLoad.exe --screenshot out.png 30 "Home network"`: render the window after 30 seconds, then exit. The tab header is optional. Look at it after any UI change.

## Rules

- No NuGet packages and no elevation. Both were deliberate; vendor DLLs ship with the drivers.
- Blue is the CPU, orange the Radeon, aqua the GeForce, everywhere. Amber and red mean warning and critical only.
- Never display a full command line; arguments can carry secrets. `ProcessLabel` keeps only a file or module name.
- Keep the monitor cheap: about 25% of one thread was measured on 2026-12-27 with 1,245 processes over Remote Desktop.

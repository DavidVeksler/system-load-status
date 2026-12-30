# System Load for macOS

Open **System Load.app** from Finder. The Apple silicon build targets macOS 14 or later and was exercised on an Apple M6 MacBook running macOS 27.3.

From the repository, `./scripts/run-mac.sh` builds and opens `publish/System Load.app`. Run `./scripts/build-mac.sh "/path/to/System Load.app"` to build the bundle elsewhere. The scripts use the Apple Swift toolchain and sign the local bundle ad hoc. `./scripts/verify-mac.sh` builds a temporary copy and checks its signature and sensor output. To capture a reading as JSON, run `"publish/System Load.app/Contents/MacOS/System Load" --dump sample.json`.

Use the half-filled circle in the toolbar or **View > Appearance** to choose **System**, **Light** or **Dark**. System follows the Mac’s appearance by default. The app remembers your choice. The pin button toggles **Keep on Top**.

## Readings

| Field | Source and interpretation |
|---|---|
| CPU | Mach per-core tick deltas. The total is the share of CPU time spent busy across all cores. |
| Apple GPU | IOKit accelerator driver activity. Device, renderer and tiler activity can overlap. Driver keys can vary by model and OS. Missing readings appear as a dash. |
| Unified memory | Mach VM statistics estimate app, wired and compressed memory. The GPU shares system memory with the CPU. |
| Storage | Filesystem capacity and immediately available space on the startup data volume. |
| Network | Receive and transmit rates for active `en*` interfaces with an IP address. |
| Battery | IOKit reports charge, charging and power source. |
| Thermal state | macOS reports Normal, Fair, Serious or Critical. |
| Processes | libproc CPU time and resident memory for accessible processes. 100% is one fully occupied core and multithreaded processes may exceed it. Resident memory can include shared pages. |

The first sample establishes a baseline for CPU and network deltas. The dashboard refreshes about every two seconds and holds five minutes of CPU and GPU history. Per-process GPU usage, temperatures in degrees, package wattage and fan speeds are outside the readings collected by this app.

Double-click a dashboard card to open its default tool. CPU, GPU and Unified Memory open Activity Monitor. Storage opens Disk Utility. Network and Battery open their System Settings panes. The ellipsis menu on each card lists its tools.

## Developer panes

**Agents** groups processes by the nearest recognized agent family in their live ancestry. Nested agents from another family get their own row. Claude Code executables are recognized separately from the Claude desktop app. When the ChatGPT desktop app has embedded Codex helpers, its row includes shared desktop overhead. The monitor can keep attributing a previously seen child after its parent exits. Identification uses executable names and process birth times. It does not read command lines, environments or session contents. Some editor extensions run inside generic executables and may appear only in **Processes**.

**Dev Servers** lists accessible TCP listeners and their working folders. It refreshes every five seconds while open. The default filter uses common runtimes, ports and folders below `~/Projects`. **Show all listeners** expands the list. Local links use the port to guess HTTP or HTTPS.

**Repositories** and **Worktrees** read Git metadata for primary repositories directly under `~/Projects` and linked checkouts registered with them. They show the branch, commit, changed entries and divergence from the local upstream ref. **Last Commit** in Repositories shows the checked-out revision’s commit date in local time. Hover for the time or click the heading to sort. The first visit starts a local scan. **Refresh** reruns it. Double-click a repository or worktree row to open it in Finder. Worktrees with the same folder name show enough of the directory path to tell them apart. Double-clicking an agent or process row opens Activity Monitor. A dev server row opens its local address or working folder when available.

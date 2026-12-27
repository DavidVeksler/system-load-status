# Sensor sources: CPU, GPU, temperature and network readings on Windows

| Reading | Source |
|---|---|
| CPU load per thread, process list | `NtQuerySystemInformation` |
| CPU clock | PDH `% Processor Performance` times 3.4 GHz base |
| CPU temperature, package power | MSI Afterburner shared memory (`MAHMSharedMemory`); ignored when older than 15 s |
| Total power (top right) | Sum of CPU package, R9700 and RTX 3060 power. It names any chip that does not report, and excludes the rest of the PC and power supply losses |
| R9700 load, temperatures, power, clock, fan | ADL `ADL2_New_QueryPMLogData_Get` (`atiadlxx.dll`) |
| RTX 3060 load, temperature, power, clock, fan | NVML (`nvml.dll`) |
| Video and copy engines, per-process GPU load and VRAM | PDH `GPU Engine`, `GPU Process Memory`, `GPU Adapter Memory`; adapter LUIDs matched through DXGI |
| Liquid temperature, pump speed | NZXT Kraken HID status broadcast, read-only; NZXT CAM keeps control |
| Drive temperatures | `IOCTL_STORAGE_QUERY_PROPERTY`, every 10 s, with each drive's own limits. E: (ST3000DM003) does not answer |
| Drives, network | PDH `LogicalDisk`, .NET `NetworkInterface` |
| Home network: access point, radios, clients | UniFi Network Application session API at `https://127.0.0.1:18443`, every 15 s: `stat/sysinfo`, `stat/device`, `stat/sta`, `stat/alluser` |
| Home network: internet, gateway, access point reachability | One ping each every 10 s; loss and average cover the last 10 minutes |
| Home network: infrastructure that is down | `%LOCALAPPDATA%\HomeNetworkMonitor\state.json`, written every 5 minutes by the `unifi-network` repo's health monitor |

## Home network

- **Read-only.** The only POST is the sign-in, with the account in `~/Projects/.unifi.env`, read at run time. The self-signed certificate is accepted for that loopback address only. After a refused sign-in it waits 5 minutes.
- **It runs on its own loops**, outside `Sampler`. The window shows the latest result each second and never waits for one. Controller figures older than 60 s are dimmed or shown as n/a, with the reason above them.
- **Internet is down** when neither `1.1.1.1` nor `8.8.8.8` answers three pings in a row, about 30 s. The controller has no WAN data, because the gateway is not a UniFi device.
- **Access point status** combines a ping (the wired link) with the controller's state and last report. Its uplink warns below 1000 Mbps, because its cable has failed before.
- **To clients** is the access point's wired uplink: what it receives there goes to clients. Client rates are the controller's own, about 10 s old.
- **Airtime** is `cu_total`, the share of time the channel is busy, neighbours included.
- **Alert row:** internet down or losing 20% of pings, access point offline or not reporting, and a slow uplink. Controller and health monitor trouble stays in the pane.
- **Not reported by this access point:** temperature.
- **The two `unifi-ap-*` entries are retired extenders** still enabled in the health monitor's list. Infrastructure down for over 7 days is listed without a warning.

## Findings (2026-12-27)

- **Core load comes from the driver.** Windows reported the R9700's 3D engine at 100% while the card drew 4 W at 0 MHz. ADL activity is instantaneous, so it is polled every 100 ms and averaged per second.
- **The per-process GPU columns still use the Windows figure**, because the drivers offer no per-process load here. A process can show 100% while the card shows less.
- **A GPU card's headline is its busiest engine**, so an NVENC job is visible while the 3D engine idles.
- **The R9700 reports power in ADL sensor 73**, not 23 (ASIC power). Readings were close to Afterburner's.
- **Windows exposes no CUDA engine for the RTX 3060.** NVML core load covers it.

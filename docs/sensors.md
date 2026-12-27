# Sensor sources

| Reading | Source |
|---|---|
| CPU load per thread, process list | `NtQuerySystemInformation` |
| CPU clock | PDH `% Processor Performance` times 3.4 GHz base |
| CPU temperature, package power | MSI Afterburner shared memory (`MAHMSharedMemory`); ignored when older than 15 s |
| R9700 load, temperatures, power, clock, fan | ADL `ADL2_New_QueryPMLogData_Get` (`atiadlxx.dll`) |
| RTX 3060 load, temperature, power, clock, fan | NVML (`nvml.dll`) |
| Video and copy engines, per-process GPU load and VRAM | PDH `GPU Engine`, `GPU Process Memory`, `GPU Adapter Memory`; adapter LUIDs matched through DXGI |
| Liquid temperature, pump speed | NZXT Kraken HID status broadcast, read-only; NZXT CAM keeps control |
| Drive temperatures | `IOCTL_STORAGE_QUERY_PROPERTY`, every 10 s, with each drive's own limits. E: (ST3000DM003) does not answer |
| Drives, network | PDH `LogicalDisk`, .NET `NetworkInterface` |

## Findings (2026-12-27)

- **Core load comes from the driver.** Windows reported the R9700's 3D engine at 100% while the card drew 4 W at 0 MHz. ADL activity is instantaneous, so it is polled every 100 ms and averaged per second.
- **The per-process GPU columns still use the Windows figure**, because the drivers offer no per-process load here. A process can show 100% while the card shows less.
- **A GPU card's headline is its busiest engine**, so an NVENC job is visible while the 3D engine idles.
- **The R9700 reports power in ADL sensor 73**, not 23 (ASIC power). Readings were close to Afterburner's.
- **Windows exposes no CUDA engine for the RTX 3060.** NVML core load covers it.

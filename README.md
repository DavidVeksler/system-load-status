# System Load

A Windows load monitor built for one PC: Ryzen 9 5950X, Radeon AI PRO R9700, GeForce RTX 3060. C#, WPF, .NET 11, no NuGet packages, no elevation.

- CPU: load, per-thread bars by CCD, temperature, power, clock.
- Each GPU: core load, video and copy engines, VRAM, temperatures, power, clock, fan, five-minute history.
- Memory including commit charge, drives, physical network adapters.
- Processes with separate load and VRAM columns for each GPU, and the script or file that python, node and ffmpeg are working on.

Start it with `scripts\run.ps1`. CPU temperature and power need MSI Afterburner running.

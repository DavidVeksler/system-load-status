# Builds the app, takes one reading, and checks it against nvidia-smi and MSI Afterburner.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\SystemLoad'
$out = Join-Path $PSScriptRoot '..\artifacts\verify'
# Build servers would outlive this script and keep a piped "git push" waiting on their output handles.
dotnet build $project -c Release -v q --nologo -o $out --disable-build-servers
if ($LASTEXITCODE) { throw 'Build failed' }

$json = Join-Path $out 'reading.json'
Start-Process (Join-Path $out 'SystemLoad.exe') '--dump', "`"$json`"" -Wait
$smi = (nvidia-smi --query-gpu=temperature.gpu,memory.used,power.limit --format=csv,noheader,nounits) -split ',' | ForEach-Object { [double]$_ }
$reading = Get-Content $json -Raw | ConvertFrom-Json
$s = $reading.snapshot
$radeon, $geforce = $s.Gpus

$ab = @{}
try {
    $map = [IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting('MAHMSharedMemory', 'Read')
    $view = $map.CreateViewAccessor(0, 0, 'Read')
    for ($i = 0; $i -lt $view.ReadUInt32(12); $i++) {
        $at = $view.ReadUInt32(8) + $i * $view.ReadUInt32(16)
        $ab["$($view.ReadUInt32($at + 1316))/$($view.ReadUInt32($at + 1320))"] = $view.ReadSingle($at + 1300)
    }
    $map.Dispose()
} catch { Write-Host 'SKIP  Afterburner comparisons (not running)' }

$failed = 0
function Test-Near($name, $actual, $expected, $tolerance) {
    $ok = $null -ne $actual -and [math]::Abs($actual - $expected) -le $tolerance
    if (-not $ok) { $script:failed++ }
    '{0}  {1}: {2:0.#} (reference {3:0.#}, tolerance {4})' -f ($ok ? 'ok  ' : 'FAIL'), $name, $actual, $expected, $tolerance
}
Test-Near 'RTX 3060 temperature' $geforce.TempC $smi[0] 4
Test-Near 'RTX 3060 VRAM MiB' ($geforce.VramUsed / 1MB) $smi[1] 900
Test-Near 'RTX 3060 power limit' $geforce.LimitWatts $smi[2] 1
if ($ab.Count) {
    Test-Near 'R9700 temperature' $radeon.TempC $ab['0/0'] 6
    Test-Near 'R9700 VRAM MB' ($radeon.VramUsed / 1MB) $ab['0/49'] 1500
    Test-Near 'CPU temperature' $s.Cpu.TempC $ab['4294967295/128'] 8
    Test-Near 'RAM used MB' ($s.Memory.Used / 1MB) $ab['0/145'] 4000
}
Test-Near 'Threads' $s.Cpu.Threads.Count 32 0
# The controller runs in Docker and may be stopped, so its absence does not fail the build.
$net = $reading.homeNetwork
if ($net.Controller) {
    $radioClients = ($net.Controller.AccessPoint.Radios | Measure-Object Clients -Sum).Sum
    Test-Near 'Wi-Fi clients listed' @($net.Controller.Clients | Where-Object Link -ne 'Wired').Count $radioClients 3
} else { "SKIP  Home network ($($net.ControllerError))" }
if ($s.Problems) { $failed++; "FAIL  $($s.Problems -join '; ')" }
if ($failed) { throw "$failed check(s) failed" }

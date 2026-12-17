# Run with Windows PowerShell 5.1. Test the release executable without starting
# the tray, touching settings or connecting to the cooler.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$temp = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("WinStats-" + [guid]::NewGuid()))
try {
    Copy-Item (Join-Path $root 'WinStats.cs'), (Join-Path $root 'build.cmd') $temp.FullName
    & (Join-Path $temp.FullName 'build.cmd')
    if ($LASTEXITCODE) { throw 'Build failed' }
    $exe = Get-Item (Join-Path $temp.FullName 'WinStats.exe')
    $app = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe.FullName))
    Write-Output "Built $($exe.Length) bytes"
} finally {
    foreach ($file in 'build.cmd', 'WinStats.cs', 'WinStats.exe') {
        $path = Join-Path $temp.FullName $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    $temp.Delete()
}

$util = $app.GetType('WinStats.U')
foreach ($invalid in 0, -1, 255, [float]::NaN, [float]::PositiveInfinity) {
    if ($util::Temperature($invalid) -ne 0) { throw "Accepted temperature $invalid" }
}
if ($util::Temperature(104.5) -ne 104.5) { throw 'Dropped valid high temperature' }
if ($util::Pci(10, 31, 1) -ne '0A:1F.1') { throw 'Incorrect PCI address' }

# Fixed rates survive activity and power changes. Adaptive rate only backs off
# after five quiet seconds and always prioritizes an open popup or active cooler.
$poll = $app.GetType('WinStats.App').GetMethod('PollSeconds', [Reflection.BindingFlags]'Static,NonPublic')
foreach ($case in @(
    @(0, $false, 4999, $true,  $true,  1),
    @(0, $false, 5000, $false, $false, 2),
    @(0, $false, 5000, $true,  $false, 5),
    @(0, $false, 5000, $false, $true,  5),
    @(0, $true,  5000, $true,  $true,  1),
    @(1, $false, 5000, $true,  $true,  1),
    @(2, $true,  0,    $false, $false, 2),
    @(5, $true,  0,    $false, $false, 5)
)) {
    if ($poll.Invoke($null, $case[0..4]) -ne $case[5]) { throw "Wrong polling interval for $case" }
}

# Simulate IGCL telemetry even on systems without Intel graphics. The byte offsets
# match the x64 ctl_power_telemetry_v2_t layout in Intel's igcl_api.h.
$gpuType = $app.GetType('WinStats.GpuModule')
$intelType = $gpuType.GetNestedType('IntelSensors', 'NonPublic')
$perfType = $gpuType.GetNestedType('Perf', 'NonPublic')
$intel = [Activator]::CreateInstance($intelType)
$data = $intelType.GetField('data', 'NonPublic,Instance').GetValue($intel)
$apply = $intelType.GetMethod('Apply', [Reflection.BindingFlags]'NonPublic,Instance')
function Set-IntelSample([int]$offset, [byte]$unit, [double]$value) {
    $data[$offset] = 1
    $data[$offset + 4] = $unit
    $data[$offset + 8] = 9
    [BitConverter]::GetBytes($value).CopyTo($data, ($offset + 16))
}
function Read-IntelSample([double]$time, [double]$energy, [double]$active) {
    Set-IntelSample 8 7 $time
    Set-IntelSample 32 6 $energy
    Set-IntelSample 128 7 $active
    $perf = [Activator]::CreateInstance($perfType)
    $apply.Invoke($intel, @($perf))
    return $perf
}
Set-IntelSample 104 5 61
Set-IntelSample 352 5 74
Set-IntelSample 80 0 2200
Set-IntelSample 256 0 1750
Set-IntelSample 680 9 1200
$p = Read-IntelSample 100 200 30
if ($p.Load -ne -1 -or $p.Watts -ne 0) { throw 'Intel counters need two samples' }
$p = Read-IntelSample 105 425 33
if ($p.Load -ne 60 -or $p.Watts -ne 45 -or $p.Temp -ne 61 -or $p.MemoryTemp -ne 74 -or
    $p.Clock -ne 2200 -or $p.MemClock -ne 1750 -or $p.FanRpm -ne 1200) { throw 'Incorrect Intel telemetry' }
Set-IntelSample 104 0 55
$data[352] = 0
$p = Read-IntelSample 106 0 0
if ($p.Load -ne -1 -or $p.Watts -ne 0 -or $p.Temp -ne 0 -or $p.MemoryTemp -ne 0) {
    throw 'Intel counter reset, wrong unit or unsupported field was not ignored'
}

# Exercise the same code paths on machines with or without vendor drivers.
$cpu = $app.CreateInstance('WinStats.CpuModule')
$gpu = $app.CreateInstance('WinStats.GpuModule')
$oasis = $app.GetType('WinStats.Oasis')
try {
    $cpu.Update(0)
    $gpu.Update(0)
    $cpu.Reading = $gpu.Reading = 1
    $stamp = $oasis::TempAt
    foreach ($field in 'total', 'zones') {
        $cpu.GetType().GetField($field, 'NonPublic,Instance').SetValue($cpu, $null)
    }
    foreach ($field in 'eng', 'mem') {
        $gpu.GetType().GetField($field, 'NonPublic,Instance').SetValue($gpu, $null)
    }
    $cpu.Update(1)
    Start-Sleep -Milliseconds 500
    $cpu.Update(1)
    if ($oasis::TempAt -ne $stamp) { throw 'Fallback refreshed cooler input' }
    foreach ($name in $gpu.AdapterNames()) {
        $gpu.Selected = $name
        $gpu.Update(1)
        $rows = New-Object 'System.Collections.Generic.List[string[]]'
        $gpu.Details($rows)
        if ($rows[0][1] -ne $name) { throw "Lost selection for $name" }
        $inAdapter = $false
        $found = $false
        foreach ($row in $rows) {
            if ($null -eq $row[1]) { $inAdapter = $row[0] -eq $name }
            if ($inAdapter -and $row[0] -like 'Temperature*') {
                if ($gpu.BigText -ne $row[1]) { throw "Wrong temperature for $name" }
                Write-Output "$name - $($row[0]) $($row[1])"
                $found = $true
            }
        }
        if (!$found) { throw "Missing adapter without engine counters - $name" }
    }
} finally {
    $gpu.CloseDrivers()
}
Write-Output 'Sensor checks passed'

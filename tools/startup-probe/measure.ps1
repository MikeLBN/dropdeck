# Measures what a start costs, the way Task Manager's "Startup impact" counts it (CPU time and disk reads).
# High = more than 1 s of CPU or more than 3 MB of disk I/O. Run on GitHub's Windows machine by startup-probe.yml.
param([string]$Out = "startup-probe.md")
$ErrorActionPreference = "Stop"
Add-Type -Path "$PSScriptRoot\Probe.cs"
$cfg = Join-Path $env:APPDATA "DropDeck\config.json"
$lines = New-Object System.Collections.Generic.List[string]
function Say($s) { Write-Host $s; $lines.Add($s) }
function DiskRead { [long](Get-CimInstance Win32_PerfRawData_PerfDisk_PhysicalDisk -Filter "Name='_Total'").DiskReadBytesPersec }
function Kill-All { Get-Process DropDeck, bare -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2 }

$marks = 1, 2, 3, 5, 10, 15, 25, 40
function Run($label, $exe, [switch]$cold, [switch]$detail) {
    Kill-All
    $p0 = ""
    if ($cold) { $p0 = [Probe]::Purge(); Start-Sleep 5 }
    $d0 = DiskRead
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process $exe -PassThru
    $cpu = @()
    foreach ($m in $marks) {
        while ($sw.Elapsed.TotalSeconds -lt $m) { Start-Sleep -Milliseconds 50 }
        $p.Refresh()
        if ($p.HasExited) { $cpu += "exited"; break }
        $cpu += [int]$p.TotalProcessorTime.TotalMilliseconds
    }
    $d1 = DiskRead
    $io = [Probe]::Io($p.Id)
    $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" | ForEach-Object { $_.Name })
    $p.Refresh()
    $ws = [int]($p.WorkingSet64 / 1KB); $thr = $p.Threads.Count
    $pages = $null
    if ($detail) { $pages = [Probe]::Pages($p.Id) }
    Kill-All
    Say ("| {0} | {1} | {2:N0} | {3:N0} | {4:N0} | {5} | {6} | {7} |" -f $label, ($cpu -join " / "), (($d1 - $d0) / 1KB), ($io.ReadBytes / 1KB), $ws, $thr, ($kids -join ","), $p0)
    return $pages
}

Say "CPU ms at $($marks -join ', ') s after start · system disk reads KB (whole machine, while it ran) · process file reads KB (ReadFile only, not DLL paging) · working set KB · threads · child processes · purge"
Say ""
Say "| run | CPU ms | disk read KB | file read KB | WS KB | threads | children | purge |"
Say "|---|---|---|---|---|---|---|---|"

$bare = Resolve-Path "tools\startup-probe\bare.exe"
$dd = Resolve-Path "DropDeck.exe"

# first start writes the default settings file; then the runs
Start-Process $dd | Out-Null; Start-Sleep 8; Kill-All
$defaultCfg = Get-Content $cfg -Raw

$detail = @{}
$detail["bare cold"] = Run "bare WinForms, cold" $bare -cold -detail
Run "bare WinForms, warm" $bare | Out-Null
Run "bare WinForms, warm" $bare | Out-Null
$detail["DropDeck cold"] = Run "DropDeck default settings, cold" $dd -cold -detail
Run "DropDeck default settings, warm" $dd | Out-Null
Run "DropDeck default settings, warm" $dd | Out-Null

# no tiles in the opened island (CPU, RAM, network… are read at start for it), no mic/cam
$noTiles = $defaultCfg -replace '"info":\s*\[[^\]]*\]', '"info": []' -replace '"quick":\s*\[[^\]]*\]', '"quick": []'
Set-Content $cfg $noTiles -NoNewline -Encoding utf8NoBOM
Run "DropDeck no tiles, cold" $dd -cold | Out-Null
Run "DropDeck no tiles, warm" $dd | Out-Null
Run "DropDeck no tiles, warm" $dd | Out-Null
Set-Content $cfg $defaultCfg -NoNewline -Encoding utf8NoBOM

# precompiled (ngen): no JIT at start
$fw = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
& "$fw\ngen.exe" install $dd /nologo | Out-Host
$detail["DropDeck ngen cold"] = Run "DropDeck ngen'd, cold" $dd -cold -detail
Run "DropDeck ngen'd, warm" $dd | Out-Null
Run "DropDeck ngen'd, warm" $dd | Out-Null
& "$fw\ngen.exe" uninstall $dd /nologo | Out-Host

foreach ($k in $detail.Keys) {
    $t = $detail[$k]
    if ($t -eq $null) { continue }
    Say ""
    Say "### Working set by file, $k (KB, top 30; file pages are what a cold start reads from disk)"
    $sum = 0; foreach ($v in $t.Values) { $sum += $v }
    $priv = 0; if ($t.ContainsKey("(private)")) { $priv = $t["(private)"] }
    Say ("total {0:N0} KB, from files {1:N0} KB, private {2:N0} KB" -f $sum, ($sum - $priv), $priv)
    $t.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 30 | ForEach-Object { Say ("- {0}: {1:N0}" -f $_.Key, $_.Value) }
}
$lines | Set-Content $Out -Encoding utf8NoBOM

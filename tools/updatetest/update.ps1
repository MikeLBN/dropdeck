# Updates a DropDeck in FOLDER the way a person does: Control Center, About, "Check for updates", "Update now".  Pictures go to the log.
param([string]$Name, [string]$Folder, [string]$Token = '', [string]$Expect = 'update')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms, System.IO.Compression.FileSystem
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class M { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, int d, UIntPtr e); }
'@
[void][M]::SetProcessDPIAware()
$script:bad = 0
function Ok($c, $t) { if ($c) { "PASS [$Name] $t" } else { "FAIL [$Name] $t"; $script:bad++ } }
$exe = Join-Path $Folder 'DropDeck.exe'; $data = "$env:APPDATA\DropDeck"; $cfg = "$data\config.json"; $local = "$env:LOCALAPPDATA\DropDeck"
$A = [Windows.Automation.AutomationElement]; $Scope = [Windows.Automation.TreeScope]
$raw = New-Object Windows.Automation.CacheRequest; $raw.TreeFilter = [Windows.Automation.Automation]::RawViewCondition; [void]$raw.Activate()
function Win { $A::RootElement.FindFirst($Scope::Children, (New-Object Windows.Automation.PropertyCondition($A::NameProperty, 'DropDeck Control Center'))) }
function Texts { $w = Win; if (!$w) { return @() }; @($w.FindAll($Scope::Descendants, (New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty, [Windows.Automation.ControlType]::Text))) | % { $_.Current.Name }) }
function Click($text) {
  $w = Win; $e = $w.FindFirst($Scope::Descendants, (New-Object Windows.Automation.PropertyCondition($A::NameProperty, $text))); if (!$e) { throw "no '$text' in the window: $((Texts) -join ' | ')" }
  $r = $e.Current.BoundingRectangle; [void][M]::SetCursorPos($r.X + $r.Width / 2, $r.Y + $r.Height / 2); Start-Sleep -m 200
  [M]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -m 60; [M]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -m 500
}
function Pic($n) {
  $w = Win; if (!$w) { "no window for picture $n"; return }
  $r = $w.Current.BoundingRectangle; $b = New-Object Drawing.Bitmap ([int]$r.Width), ([int]$r.Height); $g = [Drawing.Graphics]::FromImage($b)
  $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $b.Size); $ms = New-Object IO.MemoryStream; $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
  $s = [Convert]::ToBase64String($ms.ToArray()); for ($i = 0; $i -lt $s.Length; $i += 4000) { "PIC ${Name}-$n " + $s.Substring($i, [Math]::Min(4000, $s.Length - $i)) }
}
function WaitFor($secs, [scriptblock]$c) { for ($i = 0; $i -lt $secs * 2; $i++) { if (& $c) { return $true }; Start-Sleep -m 500 }; $false }
function Ver($p) { (Get-Item $p).VersionInfo.FileVersion }
function Leaves($o, $path) { foreach ($q in $o.PSObject.Properties) { $k = "$path/$($q.Name)"; if ($q.Value -is [Management.Automation.PSCustomObject]) { Leaves $q.Value $k } elseif ($k -notin '/updateToken', '/version', '/actions') { "$k=" + ((ConvertTo-Json $q.Value -Depth 9 -Compress) -replace '\.0$') } } }
function Kept($a, $b) { $x = @(Leaves ($a | ConvertFrom-Json) ''); $y = @(Leaves ($b | ConvertFrom-Json) ''); $lost = @($x | ? { $_ -notin $y }); if ($lost) { Write-Host "CHANGED: $($lost -join '  ;  ')" }; $x.Count -gt 30 -and !$lost }

Get-Process DropDeck -EA 0 | Stop-Process -Force; Start-Sleep 1
Remove-Item $data, $local -Recurse -Force -EA 0; Remove-Item "$env:TEMP\DropDeck-update-*" -Recurse -Force -EA 0
"== $Name =="; "limit left without signing in: " + (curl.exe -s https://api.github.com/rate_limit | ConvertFrom-Json).resources.core.remaining
$from = Ver $exe; "starts as $from"

# settings of its own, saved by this version itself, then the token
Start-Process $exe; [void](WaitFor 20 { Test-Path $cfg }); Start-Sleep 4; Get-Process DropDeck | Stop-Process -Force; Start-Sleep 1
$o = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json
$o | Add-Member accent '#30D158' -Force; $o | Add-Member columns 4 -Force; $o | Add-Member robocopyFlags '/R:3 /W:7' -Force; $o.actions[0].name = 'My player'
if ($Token) { $o | Add-Member updateToken $Token -Force }
[IO.File]::WriteAllText($cfg, ($o | ConvertTo-Json -Depth 30))
$before = Get-Content $cfg -Raw -Encoding UTF8
Start-Process $exe; Start-Sleep 6
if ($Expect -ne 'message') { $now = Get-Content $cfg -Raw -Encoding UTF8 } else { $now = '' }
if ($Name -like 'new*') { Ok ($Token -and $now -notmatch 'updateToken' -and !$now.Contains($Token)) 'the saved token is gone after the first start'; Ok ((Kept $before $now) -and ($now -match 'My player')) 'every other setting is as it was' }

Start-Process $exe '--settings'; [void](WaitFor 20 { Win }); Start-Sleep 2
Click 'About'; Start-Sleep 1; Pic 'about'
$t = Texts; "about page: " + ($t -join ' | ')
if ($Name -like 'new*') { Ok (!($t -match 'token')) 'the About page has no token field' }

if ($Expect -eq 'offline') {
  $hosts = "$env:windir\System32\drivers\etc\hosts"; $h = Get-Content $hosts -Raw; Add-Content $hosts "`r`n0.0.0.0 api.github.com"; ipconfig /flushdns | Out-Null; Start-Sleep 1
  Click 'Check for updates'; [void](WaitFor 40 { !((Texts) -match 'Checking') }); $s = (Texts) -match 'reach GitHub'; "says: $s"; Ok ($s.Count -eq 1 -and $s[0] -eq "Couldn't reach GitHub.") 'no connection: one line'; Pic 'offline'
  Set-Content $hosts $h; ipconfig /flushdns | Out-Null; Start-Sleep 1
}
Click 'Check for updates'; [void](WaitFor 40 { (Texts) -match 'is available|up to date|refused|limit|private|reach|error' }); $s = (Texts) -match 'is available|up to date|refused|limit|private|reach|error'; "says: $($s -join ' | ')"; Pic 'checked'
if ($Expect -eq 'message') { Ok (!($s -match 'is available')) "this version can't check: $($s -join ' | ')" }
else {
  $latest = ([Net.WebRequest]::Create('https://github.com/' + $env:GITHUB_REPOSITORY + '/releases/latest')).GetResponse().ResponseUri.AbsolutePath.Split('/')[-1]
  Click 'Update now'
  Ok (WaitFor 90 { (Test-Path $exe) -and (Ver $exe) -ne $from }) "the exe changed: $from -> $(Ver $exe)"
  Ok ((Ver $exe) -eq ($latest.TrimStart('v') + '.0')) "it's the latest public release, $latest"
  Invoke-WebRequest "https://github.com/$env:GITHUB_REPOSITORY/releases/download/$latest/DropDeck.zip" -OutFile "$Folder\check.zip" -UseBasicParsing
  $z = [IO.Compression.ZipFile]::OpenRead("$Folder\check.zip"); $st = $z.GetEntry('DropDeck.exe').Open(); $h1 = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($st)).Replace('-', ''); $z.Dispose()
  Ok ((Get-FileHash $exe).Hash -eq $h1) 'and the same file as in that release'
  Ok (WaitFor 40 { @(Get-Process DropDeck -EA 0).Count -eq 2 }) 'the island and Control Center run again'; Start-Sleep 5
  Ok (!(Test-Path "$exe.old")) 'the previous exe is cleaned up'
  Click 'About'; Start-Sleep 1; Pic 'after'; "about page: " + ((Texts) -join ' | ')
  $now = Get-Content $cfg -Raw -Encoding UTF8
  Ok ((Kept $before $now) -and ($now -match 'My player')) 'every other setting is as it was after the update'
  if ($env:TOKEN_GONE_AFTER -eq 'yes') { Ok ($now -notmatch 'updateToken') 'no token entry in the settings after the update'; Ok (!((Texts) -match 'token')) 'no token field after the update' }
}
if ($Token) { $files = @(Get-ChildItem $data, $local -Recurse -File -EA 0 | ? { $_.FullName -ne $cfg }); Ok (!($files | ? { ([IO.File]::ReadAllText($_.FullName)).Contains($Token) })) "the token is in no log or other file ($($files.Count) looked at)" }
$errs = @(Get-Content "$local\errors.log" -EA 0 | ? { $_ -match '^\d{4}-' -and $_ -notmatch 'no default output device' }); Ok (!$errs) "no errors logged, apart from this machine having no sound device"; $errs
Get-Process DropDeck -EA 0 | Stop-Process -Force
"RESULT [$Name] " + $(if ($script:bad) { "$script:bad FAILED" } else { 'ALL PASSED' })

# Compiles the merged Pisonet setup.
#
#   .\installer\Compile.ps1
#
# Produces dist\PisonetSetup-1.0.14.exe. The payload is the shop's genuine 1.0.8
# programs (ref-1.0.8) plus anything this build has rebuilt. A rebuilt program
# is taken from dist\payload when it is there; otherwise the genuine 1.0.8 file
# is packaged, so the setup is always complete and always identifiable.

$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $PSScriptRoot        # ...\PISONET TIMER
$iss    = Join-Path $PSScriptRoot 'Pisonet.iss'
$iscc   = 'C:\Users\GGAPZ PC3\AppData\Local\Programs\Inno Setup 6\ISCC.exe'
$stage  = Join-Path $root ('dist\payload' + (Get-Date -Format 'yyyyMMddHHmmss'))
$genuine= Join-Path $root 'ref-1.0.8'

# Test installs of an earlier attempt that were left running hold their own
# folders open. Move them aside now and write a one-line .bat that removes
# them; run it after a restart (or just ignore it, it is only temp space).
$kill = Join-Path $env:TEMP 'Pisonet-cleanup.bat'
Get-ChildItem $env:TEMP -Directory -Filter 'netpagetest*' -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike '*.del' } |
    ForEach-Object {
        Move-Item $_.FullName ($_.FullName + '.del') -ErrorAction SilentlyContinue
        if (Test-Path ($_.FullName + '.del')) {
            Add-Content $kill "rmdir /s /q `"$($_.FullName + '.del')`""
        }
    }

if (-not (Test-Path $iscc)) { throw "Inno Setup compiler not found: $iscc" }
if (-not (Test-Path $genuine)) { throw "Genuine 1.0.8 payload missing: $genuine" }

# Stage a complete payload: start from the genuine 1.0.8 files, then let any
# rebuilt program take their place. The setup then reads one folder only, so it
# can never mix a rebuilt program with a missing companion file.
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
Copy-Item (Join-Path $genuine '*') $stage -Recurse -Force
# The extracted 1.0.8 folder carries its own uninstaller; that belongs to the
# old setup and must never be shipped inside the new one.
Remove-Item (Join-Path $stage 'unins*') -Force -ErrorAction SilentlyContinue
# Nor should this PC's database settings or extraction log travel to a shop.
Remove-Item (Join-Path $stage 'db.config'), (Join-Path $stage 'db-setup.log') -Force -ErrorAction SilentlyContinue
# Files kept in the repo that must replace their 1.0.8 counterparts.
$overrides = Join-Path $PSScriptRoot 'overrides'
if (Test-Path $overrides) {
    Copy-Item (Join-Path $overrides '*') $stage -Recurse -Force
    Write-Host "Overrides applied from installer\overrides"
}
# The 1.0.8 launcher points at the temp folder it was extracted in; replace it
# with one that starts the server next to itself, whatever drive that is.
$vbs = @'
Set fso = CreateObject("Scripting.FileSystemObject")
here = fso.GetParentFolderName(WScript.ScriptFullName)
Set sh = CreateObject("WScript.Shell")
sh.CurrentDirectory = here
sh.Run """" & here & "\Pisonet.Server.exe"" --port 8080", 0, False
'@
Set-Content -Path (Join-Path $stage 'Pisonet.Server.vbs') -Value $vbs -Encoding ASCII

$rebuilt = Join-Path $root 'bin'
$programs = 'Pisonet.Server.exe','Pisonet.Agent.exe','Pisonet.StatusBoard.exe',
            'Pisonet.TimerStub.exe','Pisonet.Watchdog.exe'
Write-Host "Payload"
foreach ($exe in $programs) {
    $mine = Join-Path $rebuilt $exe
    if (Test-Path $mine) {
        Copy-Item $mine $stage -Force
        Write-Host ("  {0,-24} rebuilt  ({1:N0} bytes)" -f $exe, (Get-Item $mine).Length)
    } else {
        Write-Host ("  {0,-24} genuine 1.0.8 ({1:N0} bytes)" -f $exe,
                    (Get-Item (Join-Path $genuine $exe)).Length)
    }
}

# The admin page ships with the server, so a rebuilt page must go out too.
$page = Join-Path $root 'src\Server\admin.html'
Copy-Item $page $stage -Force
Write-Host ("  {0,-24} source   ({1:N0} bytes)" -f 'admin.html', (Get-Item $page).Length)

Write-Host "Compiling..."
& $iscc "/DPayloadDir=$stage" $iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }

$out = Join-Path $root 'dist\PisonetSetup-1.0.14.exe'
if (-not (Test-Path $out)) { throw "Setup was not produced: $out" }
$item = Get-Item $out
Write-Host ""
Write-Host ("Installer: {0}" -f $item.FullName)
Write-Host ("Size:      {0:N1} MB" -f ($item.Length / 1MB))

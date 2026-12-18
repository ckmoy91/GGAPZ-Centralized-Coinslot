$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$bin  = Join-Path $root "bin"
$log  = Join-Path $root "build.log"
New-Item -ItemType Directory -Force -Path $bin | Out-Null
"" | Set-Content -Path $log

function Log($msg) {
    Write-Host $msg
    Add-Content -Path $log -Value ([string]$msg)
}

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) {
    throw "Could not find the .NET Framework C# compiler (csc.exe)."
}

Log "Using compiler: $csc"

# No System.Data.Odbc reference here on purpose. The MySQL code asks Windows
# for the ODBC provider at runtime by name, so the compiler does not need the
# file and CS0006 cannot happen.
try {
    $loc = [System.Data.Odbc.OdbcConnection].Assembly.Location
    Log "ODBC runtime type: OK -> $loc"
} catch {
    Log "ODBC runtime type: MISSING (MySQL mode will not start; JSON mode still works)"
}

$common = @(
    "-nologo", "-optimize+",
    "-r:System.dll", "-r:System.Core.dll", "-r:System.Data.dll", "-r:System.Web.Extensions.dll"
)

function Build-Exe($name, $srcDir, $target, $extraRefs) {
    $files = @(Get-ChildItem (Join-Path $root $srcDir) -Filter *.cs |
               ForEach-Object { $_.FullName })
    if ($files.Count -eq 0) { throw "No .cs files in $srcDir" }

    $cscArgs = @()
    $cscArgs += $common
    $cscArgs += "-target:$target"
    $cscArgs += ("-out:" + (Join-Path $bin $name))
    $cscArgs += $extraRefs
    $cscArgs += $files

    Log ""
    Log "=== Building $name ==="

    $output = & $csc @cscArgs 2>&1
    foreach ($line in $output) { Log $line }

    if ($LASTEXITCODE -ne 0) {
        throw "Build failed: $name. The compiler messages are above and saved in build.log"
    }
    Log "  OK: $name"
}

Build-Exe "Pisonet.Server.exe"    "src\Server"    "exe"    @()
Build-Exe "Pisonet.Agent.exe"     "src\Agent"     "winexe" @("-r:System.Windows.Forms.dll", "-r:System.Drawing.dll")
Build-Exe "Pisonet.TimerStub.exe" "src\TimerStub" "exe"    @()
# Separate process so ending the kiosk in Task Manager does not also end the
# thing that puts it back.
Build-Exe "Pisonet.Watchdog.exe" "src\Watchdog" "winexe" @()
Build-Exe "Pisonet.StatusBoard.exe" "src\StatusBoard" "winexe" @("-r:System.Windows.Forms.dll", "-r:System.Drawing.dll")

Copy-Item (Join-Path $root "src\Server\admin.html") (Join-Path $bin "admin.html") -Force

# Kiosk wallpaper for the agent. An animated GIF wins over the still image
# because the agent checks the GIF names first.
foreach ($w in @("wallpaper.gif","wallpaper.animation.gif","bg.gif","background.gif",
                 "wallpaper.jpg","wallpaper.jpeg","wallpaper.png","bg.jpg","bg.png","background.jpg","background.png")) {
    $wp = Join-Path $root ("src\Agent\" + $w)
    if (Test-Path $wp) {
        Copy-Item $wp (Join-Path $bin $w) -Force
        Log ("  copied src\Agent\$w -> bin\$w  (" + (Get-Item $wp).Length + " bytes)")
    }
}
$animGif = Join-Path $root "src\Agent\wallpaper.gif"
$still = Join-Path $root "src\Agent\wallpaper.jpg"
if ((Test-Path $animGif) -and (Test-Path $still)) {
    Log "  NOTE: wallpaper.gif is present, so it is used instead of wallpaper.jpg"
}

# GGAPZ logo shown above the agent's login menu. Named agentlogo.png so it
# cannot collide with the status board's logo.png in bin.
$agentLogo = Join-Path $root "src\Agent\agentlogo.png"
if (Test-Path $agentLogo) {
    Copy-Item $agentLogo (Join-Path $bin "agentlogo.png") -Force
    Log ("  copied src\Agent\agentlogo.png -> bin\agentlogo.png  (" + (Get-Item $agentLogo).Length + " bytes)")
} else {
    Log "  NOTE: src\Agent\agentlogo.png is missing - the login screen shows no logo"
}

# Timer warning sounds and login-screen music for the agent.
foreach ($snd in @("warn1min.mp3","warn12sec.mp3","bgmusic.mp3")) {
    $sf = Join-Path $root ("src\Agent\" + $snd)
    if (Test-Path $sf) {
        Copy-Item $sf (Join-Path $bin $snd) -Force
        Log ("  copied src\Agent\$snd -> bin\$snd  (" + (Get-Item $sf).Length + " bytes)")
    } else {
        Log "  WARNING: src\Agent\$snd is MISSING - the agent will fall back to beep tones"
    }
}

$statusLogo = Join-Path $root "src\StatusBoard\logo.png"
if (Test-Path $statusLogo) {
    Copy-Item $statusLogo (Join-Path $bin "logo.png") -Force
    Log "  copied src\StatusBoard\logo.png -> bin\logo.png"
}

# Optional icon for the status board PC tiles.
$statusIcon = Join-Path $root "src\StatusBoard\pcicon.png"
if (Test-Path $statusIcon) {
    Copy-Item $statusIcon (Join-Path $bin "pcicon.png") -Force
    Log "  copied src\StatusBoard\pcicon.png -> bin\pcicon.png"
}

$dbConfig = Join-Path $bin "db.config"
if (-not (Test-Path $dbConfig)) {
    Copy-Item (Join-Path $root "db.config.example") $dbConfig
    Log "  created bin\db.config (edit Driver/User/Password for your XAMPP)"
}

Log ""
Log "Build complete. Output: $bin"
Log ""
Log "Storage:"
Log "  MySQL : edit bin\db.config, then run .\bin\Pisonet.Server.exe"
Log "  JSON  : run .\bin\Pisonet.Server.exe --db json"

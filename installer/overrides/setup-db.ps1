param(
    # Never mandatory: the setup runs this hidden, and a mandatory parameter
    # turns a missing argument into an invisible "Supply values for..." prompt
    # that waits forever. With a default the script always runs or fails fast.
    [string]$AppDir = '',
    [string]$MysqlBin = ''
)

$ErrorActionPreference = 'Stop'
if (-not $AppDir) { $AppDir = Split-Path -Parent $MyInvocation.MyCommand.Path }
$logPath = Join-Path $AppDir 'db-setup.log'
$tmpCnf = $null
$tmpSql = $null

function Write-Log([string]$Message) {
    Add-Content -Path $logPath -Value ($Message) -Encoding UTF8
    Write-Output $Message
}

try {
    $configPath = Join-Path $AppDir 'db.config'
    if (-not (Test-Path $configPath)) {
        $example = Join-Path $AppDir 'db.config.example'
        if (Test-Path $example) { Copy-Item -Path $example -Destination $configPath -Force }
    }
    if (-not (Test-Path $configPath)) { throw 'db.config was not found next to the server.' }
    $cfg = Get-Content -Path $configPath -Raw | ConvertFrom-Json
    if (-not $cfg.Server -or -not $cfg.Database -or -not $cfg.User) { throw 'db.config is incomplete.' }

    $mysql = $null
    if ($MysqlBin) {
        if (Test-Path $MysqlBin -PathType Leaf) {
            $mysql = $MysqlBin
        } else {
            foreach ($name in @('mysql.exe', 'mariadb.exe')) {
                $candidate = Join-Path $MysqlBin $name
                if (Test-Path $candidate) { $mysql = $candidate; break }
            }
        }
    }
    if (-not $mysql) {
        foreach ($base in @('C:\xampp\mysql\bin', 'C:\Program Files\MariaDB 11.4\bin', 'C:\Program Files\MySQL\MySQL Server 8.0\bin')) {
            foreach ($name in @('mysql.exe', 'mariadb.exe')) {
                $candidate = Join-Path $base $name
                if (Test-Path $candidate) { $mysql = $candidate; break }
            }
            if ($mysql) { break }
        }
    }
    if (-not $mysql) {
        $cmd = Get-Command mysql.exe -ErrorAction SilentlyContinue
        if ($cmd) { $mysql = $cmd.Source }
    }
    if (-not $mysql) {
        Write-Log 'mysql.exe was not found. The database schema was not imported.'
        exit 2
    }

    Write-Log ('Using MySQL client: ' + $mysql)
    Write-Log ('Database: ' + $cfg.Server + ':' + $cfg.Port + '/' + $cfg.Database + ' as ' + $cfg.User)

    $tmpCnf = Join-Path $env:TEMP ('pisonet-db-' + [guid]::NewGuid().ToString('N') + '.cnf')
    $password = [string]$cfg.Password
    $password = $password.Replace('\', '\\').Replace('"', '\"')
    @(
        '[client]',
        'protocol=TCP',
        ('host=' + $cfg.Server),
        ('port=' + $cfg.Port),
        ('user=' + $cfg.User),
        ('password="' + $password + '"')
    ) | Set-Content -Path $tmpCnf -Encoding ASCII

    $dbName = '`' + ([string]$cfg.Database).Replace('`', '``') + '`'
    $createOut = & $mysql "--defaults-extra-file=$tmpCnf" -e "CREATE DATABASE IF NOT EXISTS $dbName CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;" 2>&1
    if ($createOut) { $createOut | Add-Content -Path $logPath -Encoding UTF8 }
    if ($LASTEXITCODE -ne 0) {
        throw ('Could not create the database (mysql exit code ' + $LASTEXITCODE + '). ' +
               'Make sure MySQL/MariaDB is running (for XAMPP start MySQL in the XAMPP Control Panel), ' +
               'then run setup-db.ps1 again or start the server.')
    }

    $schemaPath = Join-Path $AppDir 'schema.sql'
    if (-not (Test-Path $schemaPath)) { throw 'schema.sql was not found next to the server.' }
    $sql = Get-Content -Path $schemaPath -Raw
    $sql = [regex]::Replace($sql, '(?im)^\s*CREATE\s+DATABASE\b[^;]*;\s*', '')
    $sql = [regex]::Replace($sql, '(?im)^\s*USE\s+[^;]*;\s*', '')
    $sql = "USE $dbName;`r`n" + $sql

    $tmpSql = Join-Path $env:TEMP ('pisonet-schema-' + [guid]::NewGuid().ToString('N') + '.sql')
    [System.IO.File]::WriteAllText($tmpSql, $sql, (New-Object System.Text.UTF8Encoding($false)))

    $importOutput = Get-Content -Path $tmpSql -Raw | & $mysql "--defaults-extra-file=$tmpCnf" 2>&1
    if ($importOutput) { $importOutput | Add-Content -Path $logPath -Encoding UTF8 }
    if ($LASTEXITCODE -ne 0) { throw ('Schema import failed (mysql exit code ' + $LASTEXITCODE + ').') }

    Write-Log 'Database schema imported successfully.'
    exit 0
}
catch {
    Write-Log ('ERROR: ' + $_.Exception.Message)
    exit 1
}
finally {
    if ($tmpCnf -and (Test-Path $tmpCnf)) { Remove-Item -Path $tmpCnf -Force -ErrorAction SilentlyContinue }
    if ($tmpSql -and (Test-Path $tmpSql)) { Remove-Item -Path $tmpSql -Force -ErrorAction SilentlyContinue }
}
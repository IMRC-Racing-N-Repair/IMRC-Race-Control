$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
[xml]$project = Get-Content src/IMRCRaceControl.App/IMRCRaceControl.App.csproj
$version = [string]$project.Project.PropertyGroup.Version
$local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$legacy = Join-Path $local 'IMRCRaceControl.App'
$root = Join-Path $local 'IMRC Racing N Repair/Race Control'
$program = Join-Path $root 'Program'
$data = Join-Path $root 'Data'
$logs = Join-Path $root 'Logs'
$installer = Join-Path (Get-Location) 'artifacts/releases/RaceControl-Installer.exe'
$baseline = Join-Path $env:RUNNER_TEMP 'RaceControl-031-Installer.exe'
function Run-Setup([string]$Exe, [string[]]$Arguments) {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
    if (-not $process.WaitForExit(180000)) { throw 'Installer did not complete within three minutes.' }
    if ($process.ExitCode -ne 0) {
        $logDir = Join-Path $logs 'Installer'
        if (Test-Path $logDir) { Get-ChildItem $logDir -Filter '*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 2 | ForEach-Object { Get-Content $_.FullName -Tail 50 } }
        throw "Install failed: $($process.ExitCode)"
    }
}
function Installed-Version([string]$Dir) {
    $exe = Join-Path $Dir 'current/IMRCRaceControl.exe'
    if (-not (Test-Path $exe)) { throw "Program not found at $Dir" }
    return ([Version](Get-Item $exe).VersionInfo.FileVersion).ToString(3)
}
# A fresh runner contains no operator data. Refuse to alter any unexpected installation.
if ((Test-Path $legacy) -or (Test-Path $program)) { throw 'Unexpected pre-existing program on isolated runner' }
Invoke-WebRequest -Uri 'https://github.com/IMRC-Racing-N-Repair/IMRC-Race-Control/releases/download/v0.17.31/RaceControl-Installer.exe' -OutFile $baseline
Run-Setup $baseline @('--silent','--installto',"`"$legacy`"")
if ((Installed-Version $legacy) -ne '0.17.31') { throw 'Old install fixture failed' }
New-Item $data -ItemType Directory -Force | Out-Null
New-Item $logs -ItemType Directory -Force | Out-Null
$sentinel = Join-Path $data 'Migration-fixture.txt'
Set-Content $sentinel 'preserve saved data'
Set-Content (Join-Path $logs 'migration-fixture.log') 'preserve log'
$hash = (Get-FileHash $sentinel).Hash
# Default install—not --installto—must migrate the old program, register it and retain the data.
Run-Setup $installer @('--silent')
if ((Installed-Version $program) -ne $version) { throw 'Unified migration version mismatch' }
if (Test-Path $legacy) { throw 'Old default program directory remains' }
$registered = (Get-ItemProperty 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/IMRCRaceControl.App').InstallLocation
if ([IO.Path]::GetFullPath($registered).TrimEnd('\') -ne [IO.Path]::GetFullPath($program).TrimEnd('\')) { throw 'Windows registration does not point to Program' }
if ((Get-FileHash $sentinel).Hash -ne $hash -or -not (Test-Path (Join-Path $logs 'migration-fixture.log'))) { throw 'Data or logs changed during migration' }
$progress = Get-ChildItem (Join-Path $logs 'Installer') -Filter 'Migration-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$progress -or (Get-Content $progress.FullName -Raw) -notmatch 'Moving existing Race Control program files') { throw 'Migration progress was not recorded' }
Run-Setup $installer @('--silent')
if ((Installed-Version $program) -ne $version -or (Get-FileHash $sentinel).Hash -ne $hash) { throw 'Repair did not retain the unified program/data' }
$diagnosticExe = [IO.Path]::GetFullPath((Join-Path $program 'current/IMRCRaceControl.exe'))
$diagnostic = Start-Process -FilePath $diagnosticExe -ArgumentList '--diagnose-install' -PassThru
if (!$diagnostic.WaitForExit(30000)) { throw 'Installed diagnostic run timed out.' }
if ($diagnostic.ExitCode -ne 0) { throw 'Installed diagnostic run failed.' }
$updateLog = Get-ChildItem (Join-Path $logs 'Updater') -Filter 'Updater-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$updateLog) { throw 'Installed updater diagnostic log is missing.' }
$diagnosticText = Get-Content $updateLog.FullName -Raw
if (!$diagnosticText.Contains("running=v$version") -or !$diagnosticText.Contains($diagnosticExe) -or !$diagnosticText.Contains("file version=$version") -or !$diagnosticText.Contains('WINDOWS REGISTRATION')) { throw 'Installed diagnostic identity/path/version was not logged.' }
if ($env:GITHUB_SHA -and !$diagnosticText.Contains("build commit=$env:GITHUB_SHA")) { throw 'Installed diagnostic build commit mismatch.' }
Write-Host "PASS: installed app logs its actual version, executable path, build identity and Windows registration."
Write-Host "PASS: old 0.17.31 folder migrated, active registry correct, real silent installer repair, data/log sentinels preserved, moving-files progress logged; installed $version."

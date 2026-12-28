# Removes program, scheduled task and desktop shortcut. Settings, logs and reports in %USERPROFILE%\Gamesmonitor are kept.
# Entfernt Programm, Aufgabe und Verknüpfung. Einstellungen, Protokolle und Berichte bleiben erhalten.
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'Gamesmonitor'),
    [string]$TaskName = 'Gamesmonitor',
    [string]$Desktop = [Environment]::GetFolderPath('Desktop'),
    [switch]$Pause
)
$ErrorActionPreference = 'Stop'
$de = (Get-UICulture).TwoLetterISOLanguageName -eq 'de'
function Get-Msg($german, $english) { if ($de) { $german } else { $english } }

$me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $list = '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-InstallDir', "`"$InstallDir`"",
        '-TaskName', "`"$TaskName`"", '-Desktop', "`"$Desktop`"", '-Pause'
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $list }
    catch { Write-Host (Get-Msg 'Abgebrochen: Ohne Administratorrechte geht es nicht.' 'Cancelled: administrator rights are required.') -ForegroundColor Yellow }
    return
}

try {
    # Programmpfad aus der Aufgabe lesen, damit auch eine Installation an anderer Stelle beendet wird
    $exes = @(Join-Path $InstallDir 'Gamesmonitor.exe')
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) { $exes += $task.Actions[0].Execute }
    Get-Process Gamesmonitor -ErrorAction SilentlyContinue | Where-Object { $exes -contains $_.Path } | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(5000) | Out-Null }
    if ($task) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false }
    $lnk = Join-Path $Desktop "$TaskName.lnk"
    if (Test-Path $lnk) { Remove-Item $lnk }
    # Nur löschen, wenn es wirklich der Programmordner ist
    if (Test-Path (Join-Path $InstallDir 'Gamesmonitor.exe')) { Remove-Item $InstallDir -Recurse -Force }
    Write-Host (Get-Msg "Gamesmonitor wurde entfernt. Deine Einstellungen und Berichte liegen weiter in $env:USERPROFILE\Gamesmonitor." "Gamesmonitor has been removed. Your settings and reports are still in $env:USERPROFILE\Gamesmonitor.") -ForegroundColor Green
}
catch {
    Write-Host "$(Get-Msg 'Fehler' 'Error'): $($_.Exception.Message)" -ForegroundColor Red
    $failed = $true
}
if ($Pause) { Read-Host (Get-Msg 'Eingabetaste zum Schließen' 'Press Enter to close') | Out-Null }
if ($failed) { exit 1 }

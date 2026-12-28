# Spielmonitor einrichten (braucht einmalig Administratorrechte)
# - Aufgabe "Spielmonitor" in der Aufgabenplanung: startet bei der Anmeldung mit höchsten Rechten, ohne UAC-Abfrage
#   (Administratorrechte sind für die FPS-Messung nötig)
# - Desktop-Verknüpfung "Spielmonitor", die genau diese Aufgabe startet
param([string]$AppPath = (Join-Path $PSScriptRoot 'app\Spielmonitor.exe'))

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $AppPath)) { throw "Spielmonitor.exe nicht gefunden: $AppPath" }

$user = "$env:USERDOMAIN\$env:USERNAME"
$action = New-ScheduledTaskAction -Execute $AppPath -WorkingDirectory (Split-Path $AppPath)
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$trigger.Delay = 'PT10S'
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -Priority 4
Register-ScheduledTask -TaskName 'Spielmonitor' -Action $action -Trigger $trigger -Principal $principal `
    -Settings $settings -Description 'Spielmonitor: Overlay auf Monitor 2, FPS/CPU/GPU/Laufwerk, Absturzberichte, Weißschutz' -Force | Out-Null

$desktop = [Environment]::GetFolderPath('Desktop')
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut((Join-Path $desktop 'Spielmonitor.lnk'))
$lnk.TargetPath = Join-Path $env:WINDIR 'System32\schtasks.exe'
$lnk.Arguments = '/run /tn "Spielmonitor"'
$lnk.IconLocation = "$AppPath,0"
$lnk.WindowStyle = 7
$lnk.Description = 'Spielmonitor starten (mit Administratorrechten, ohne Abfrage)'
$lnk.Save()

"Aufgabe 'Spielmonitor' eingerichtet (Start bei Anmeldung, höchste Rechte)."
"Verknüpfung: $(Join-Path $desktop 'Spielmonitor.lnk')"

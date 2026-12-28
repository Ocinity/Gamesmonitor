# Entfernt Autostart-Aufgabe und Desktop-Verknüpfung. Programm, Protokolle und Absturzberichte bleiben erhalten.
$ErrorActionPreference = 'Continue'
Get-Process Spielmonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Unregister-ScheduledTask -TaskName 'Spielmonitor' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Spielmonitor.lnk') -ErrorAction SilentlyContinue
"Autostart und Verknüpfung entfernt."

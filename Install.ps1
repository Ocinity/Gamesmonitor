# Installs Spielmonitor (asks for administrator rights once) / richtet den Spielmonitor ein
# - copies the program to C:\Program Files\Spielmonitor, where only administrators can change it
# - scheduled task "Spielmonitor": starts at logon with highest privileges, without a UAC prompt (needed for FPS)
# - desktop shortcut that starts this task
param(
    [string]$Source = (Join-Path $PSScriptRoot 'app'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'Spielmonitor'),
    [string]$TaskName = 'Spielmonitor',
    [string]$User = "$env:USERDOMAIN\$env:USERNAME",
    [string]$Desktop = [Environment]::GetFolderPath('Desktop'),
    [switch]$NoStart,
    [switch]$Pause
)
$ErrorActionPreference = 'Stop'
$de = (Get-UICulture).TwoLetterISOLanguageName -eq 'de'
function Get-Msg($german, $english) { if ($de) { $german } else { $english } }

# Mit Administratorrechten neu starten; Benutzer und Desktop mitgeben, falls ein anderes Admin-Konto bestätigt
$me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $list = '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Source', "`"$Source`"",
        '-InstallDir', "`"$InstallDir`"", '-TaskName', "`"$TaskName`"", '-User', "`"$User`"", '-Desktop', "`"$Desktop`"", '-Pause'
    if ($NoStart) { $list += '-NoStart' }
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $list }
    catch { Write-Host (Get-Msg 'Abgebrochen: Ohne Administratorrechte geht es nicht.' 'Cancelled: administrator rights are required.') -ForegroundColor Yellow }
    return
}

try {
    if (-not (Test-Path (Join-Path $Source 'Spielmonitor.exe'))) {
        throw (Get-Msg "Spielmonitor.exe nicht gefunden in: $Source. Wurde die ZIP-Datei vollständig entpackt?" "Spielmonitor.exe not found in: $Source. Did you extract the whole ZIP file?")
    }
    if (-not (Test-Path (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App\8.*'))) {
        throw (Get-Msg 'Es fehlt die ".NET 8 Desktop Runtime (x64)". Bitte hier laden, installieren und dann erneut starten: https://dotnet.microsoft.com/download/dotnet/8.0' `
            'The ".NET 8 Desktop Runtime (x64)" is missing. Please get it here, install it and run this again: https://dotnet.microsoft.com/download/dotnet/8.0')
    }

    # Laufende Version beenden (nur Prozesse aus dem Zielordner), dann kopieren
    $exe = Join-Path $InstallDir 'Spielmonitor.exe'
    Get-Process Spielmonitor -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(5000) | Out-Null }
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    Copy-Item (Join-Path $Source '*') $InstallDir -Recurse -Force
    Get-ChildItem $InstallDir -Recurse -File | Unblock-File

    $action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $InstallDir
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
    $trigger.Delay = 'PT10S'
    $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -Priority 4
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal `
        -Settings $settings -Description 'Spielmonitor: game overlay for the second monitor' -Force | Out-Null

    $ws = New-Object -ComObject WScript.Shell
    $lnk = $ws.CreateShortcut((Join-Path $Desktop "$TaskName.lnk"))
    $lnk.TargetPath = Join-Path $env:WINDIR 'System32\schtasks.exe'
    $lnk.Arguments = "/run /tn `"$TaskName`""
    $lnk.IconLocation = "$exe,0"
    $lnk.WindowStyle = 7
    $lnk.Description = 'Spielmonitor'
    $lnk.Save()

    if (-not $NoStart) { Start-ScheduledTask -TaskName $TaskName }
    Write-Host (Get-Msg "Fertig. Spielmonitor liegt in $InstallDir und startet ab jetzt bei der Anmeldung." "Done. Spielmonitor is in $InstallDir and now starts when you sign in.") -ForegroundColor Green
}
catch {
    Write-Host "$(Get-Msg 'Fehler' 'Error'): $($_.Exception.Message)" -ForegroundColor Red
    $failed = $true
}
if ($Pause) { Read-Host (Get-Msg 'Eingabetaste zum Schließen' 'Press Enter to close') | Out-Null }
if ($failed) { exit 1 }

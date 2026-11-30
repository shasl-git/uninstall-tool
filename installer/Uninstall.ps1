$ErrorActionPreference = 'Continue'

# Removes leftovers from the old system-wide installer (Program Files + Start Menu + ARP).
$destDir = Join-Path $env:ProgramFiles 'Clear Uninstall'
Remove-Item 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ClearUninstall' -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Clear Uninstall.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Clear Uninstall.lnk') -Force -ErrorAction SilentlyContinue

if (Test-Path $destDir) {
    try {
        Remove-Item $destDir -Recurse -Force -ErrorAction Stop
    }
    catch {
        Start-Process -FilePath 'cmd.exe' -Verb RunAs -WindowStyle Hidden -ArgumentList '/c', "timeout /t 1 /nobreak > nul & rmdir /s /q `"$destDir`""
    }
}

$repo = Split-Path -Parent $PSScriptRoot
Remove-Item (Join-Path $repo 'dist\Clear Uninstall.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $repo 'dist\ClearUnisntall.lnk') -Force -ErrorAction SilentlyContinue

Write-Output 'Системные следы Clear Uninstall очищены. Рабочая папка проекта не удалялась.'

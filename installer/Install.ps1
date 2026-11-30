$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$source = Join-Path $repo 'dist\ClearUninstall.exe'
if (-not (Test-Path $source)) {
    throw "Нет собранного dist\ClearUninstall.exe. Сначала выполните publish."
}

# Portable only: keep the app inside the project folder. Do not touch Program Files.
$shortcutPath = Join-Path $repo 'dist\Clear Uninstall.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $source
$shortcut.WorkingDirectory = (Join-Path $repo 'dist')
$shortcut.Description = 'Clear Uninstall (portable)'
$shortcut.IconLocation = "$source,0"
$shortcut.Save()

Write-Output "Портативная сборка: $source"
Write-Output "Ярлык рядом с exe: $shortcutPath"
Write-Output "В Program Files и реестр Windows ничего не записывается."

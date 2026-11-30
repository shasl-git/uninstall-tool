$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo
$dist = Join-Path $repo 'dist'
$wix = Join-Path $repo '.tools\wix\wix.exe'

if (-not (Test-Path $wix)) {
    dotnet tool install wix --version 5.0.2 --tool-path (Join-Path $repo '.tools\wix')
}

New-Item -ItemType Directory -Force -Path $dist | Out-Null
$exe = Join-Path $dist 'ClearUninstall.exe'

dotnet publish (Join-Path $repo 'src\ClearUninstall\ClearUninstall.csproj') `
    -c Release -r win-x64 --self-contained true -o $dist `
    /p:PublishSingleFile=true `
    /p:IncludeNativeLibrariesForSelfExtract=true `
    /p:EnableCompressionInSingleFile=true
if ($LASTEXITCODE -ne 0) {
    if (-not (Test-Path $exe)) { exit $LASTEXITCODE }
    Write-Warning "Сборка exe пропущена: файл занят. Берётся уже собранный $exe"
}

& $wix extension add WixToolset.UI.wixext/5.0.2
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$ui = Get-ChildItem (Join-Path $repo '.wix\extensions\WixToolset.UI.wixext') -Recurse -Filter 'WixToolset.UI.wixext.dll' |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $ui) { throw 'Не найдено расширение WixToolset.UI.wixext.' }

& $wix build (Join-Path $PSScriptRoot 'Package.wxs') `
    -ext $ui `
    -d "ExeSource=$exe" `
    -culture ru-RU `
    -arch x64 `
    -o (Join-Path $dist 'ClearUninstall-Setup.msi')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Output "Готово: $dist\ClearUninstall-Setup.msi"
Write-Output "Портативный файл: $dist\ClearUninstall.exe"

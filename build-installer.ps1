param([switch]$SkipPublish, [switch]$NoShortcuts, [string]$AutoCADDir = 'C:\Program Files\Autodesk\AutoCAD 2024')
$ErrorActionPreference='Stop'
if(-not $SkipPublish){& (Join-Path $PSScriptRoot 'build.ps1') -Portable -NoShortcuts:$NoShortcuts -AutoCADDir $AutoCADDir}
$compiler=Join-Path $PSScriptRoot '.tools\nsis-3.13\makensis.exe'
if(-not(Test-Path -LiteralPath $compiler -PathType Leaf)){
    $toolRoot=Join-Path $PSScriptRoot '.tools'
    New-Item -ItemType Directory -Force -Path $toolRoot | Out-Null
    $archive=Join-Path $toolRoot 'nsis-3.13.zip'
    & curl.exe -L --fail --silent --show-error --output $archive 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip'
    if($LASTEXITCODE -ne 0){throw 'Не удалось получить официальный компилятор NSIS.'}
    Expand-Archive -LiteralPath $archive -DestinationPath $toolRoot -Force
}
$appDirectory=Join-Path $PSScriptRoot 'dist\Выпуск документации'
$outputDirectory=Join-Path $PSScriptRoot 'output\installer'
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$projectVersion=([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'app\ReleaseBuilder\ReleaseBuilder.csproj') -Raw)).Project.PropertyGroup.InformationalVersion
if($projectVersion -notmatch '^\d+\.\d+\.\d+$'){throw 'Версия установщика должна иметь вид 1.0.1.'}
$installer=Join-Path $outputDirectory "Выпуск документации $projectVersion — установщик.exe"
$script=Join-Path $PSScriptRoot 'installer\ReleaseBuilder.nsi'
# Explicit Unicode source encoding; source files and product name contain Cyrillic.
& $compiler /V3 /INPUTCHARSET UTF8 "/DAPP_DIR=$appDirectory" "/DOUT_FILE=$installer" "/DAPP_VERSION=$projectVersion" $script
if($LASTEXITCODE -ne 0){throw 'Не удалось собрать установщик.'}
Get-Item -LiteralPath $installer | Select-Object FullName,Length

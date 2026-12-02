param([switch]$Portable, [switch]$NoShortcuts, [string]$AutoCADDir = 'C:\Program Files\Autodesk\AutoCAD 2024')
$ErrorActionPreference = 'Stop'
$releaseProject = Join-Path $PSScriptRoot 'app\ReleaseBuilder\ReleaseBuilder.csproj'
$distRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'dist'))
$releaseOutput = [IO.Path]::GetFullPath((Join-Path $distRoot 'Выпуск документации'))
$oldReleaseOutput = [IO.Path]::GetFullPath((Join-Path $distRoot 'Выпуск комплектов'))
if ((Test-Path -LiteralPath $oldReleaseOutput -PathType Container) -and -not (Test-Path -LiteralPath $releaseOutput)) {
    # Move only the known distribution directory inside this workspace.
    foreach ($candidate in @($oldReleaseOutput,$releaseOutput)) {
        if (-not [string]::Equals([IO.Path]::GetDirectoryName($candidate),$distRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Папка приложения находится вне dist.' }
    }
    foreach ($candidate in @($distRoot,$oldReleaseOutput)) {
        if ((Get-Item -LiteralPath $candidate).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Папка приложения является файловой ссылкой.' }
    }
    Move-Item -LiteralPath $oldReleaseOutput -Destination $releaseOutput
}
$cadProject = Join-Path $PSScriptRoot 'app\ReleaseBuilder.Cad2024\ReleaseBuilder.Cad2024.csproj'
& dotnet build $cadProject -c Release "-p:AutoCADDir=$AutoCADDir" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать модуль AutoCAD 2024.' }
$publishArgs = @('publish', $releaseProject, '-c', 'Release', '-r', 'win-x64', '-o', $releaseOutput, '-p:BaseOutputPath=bin/portable/', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', "-p:AutoCADDir=$AutoCADDir")
if ($Portable) { $publishArgs += @('--self-contained', 'true') } else { $publishArgs += @('--self-contained', 'false') }
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать приложение.' }
if ($NoShortcuts) { Write-Output (Join-Path $releaseOutput 'ReleaseBuilder.exe'); return }
$shortcutShell = New-Object -ComObject WScript.Shell
$newTarget = Join-Path $releaseOutput 'ReleaseBuilder.exe'
$oldTarget = Join-Path $oldReleaseOutput 'ReleaseBuilder.exe'
$installedTarget = Join-Path $env:LOCALAPPDATA 'Programs\ReleaseBuilder\ReleaseBuilder.exe'
foreach ($shortcutFolder in @($PSScriptRoot,[Environment]::GetFolderPath('DesktopDirectory'))) {
    $oldShortcut = Join-Path $shortcutFolder 'Выпуск комплектов.lnk'
    $newShortcut = Join-Path $shortcutFolder 'Выпуск документации.lnk'
    if (Test-Path -LiteralPath $newShortcut -PathType Leaf) {
        if ($shortcutShell.CreateShortcut($newShortcut).TargetPath -notin @($oldTarget,$newTarget)) {
            if ($shortcutFolder -eq [Environment]::GetFolderPath('DesktopDirectory') -or $shortcutShell.CreateShortcut($newShortcut).TargetPath -eq $installedTarget) {
                Write-Output "Сохранён ярлык установленного приложения: $newShortcut"
                continue
            }
            throw "Имя занято другим ярлыком: $newShortcut"
        }
    }
    if (Test-Path -LiteralPath $oldShortcut -PathType Leaf) {
        if ($shortcutShell.CreateShortcut($oldShortcut).TargetPath -in @($oldTarget,$newTarget)) {
            if (Test-Path -LiteralPath $newShortcut -PathType Leaf) { Remove-Item -LiteralPath $oldShortcut }
            else { Move-Item -LiteralPath $oldShortcut -Destination $newShortcut }
        }
    }
    $shortcut = $shortcutShell.CreateShortcut($newShortcut)
    $shortcut.TargetPath = $newTarget
    $shortcut.WorkingDirectory = $PSScriptRoot
    $shortcut.Description = 'Выпуск томов и комплектов документации: PDF и архив передачи'
    $shortcut.IconLocation = (Join-Path $releaseOutput 'ReleaseBuilder.ico') + ',0'
    $shortcut.Save()
}
Write-Output $newTarget

param([string]$Installer)
$ErrorActionPreference='Stop'
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if(-not $Installer){
    $projectVersion=([xml](Get-Content -LiteralPath (Join-Path $workspace 'app\ReleaseBuilder\ReleaseBuilder.csproj') -Raw)).Project.PropertyGroup.InformationalVersion
    $Installer=Join-Path $workspace "output\installer\Выпуск документации $projectVersion — установщик.exe"
}
$testRoot=Join-Path $workspace ('output\installer-smoke\'+[Guid]::NewGuid().ToString('N').Substring(0,8))
$installRoot=Join-Path $testRoot 'Приложение для проверки'
$fixture=Join-Path $testRoot 'Проект\02_РД\КЖ1'
New-Item -ItemType Directory -Path (Join-Path $fixture 'PDF'),(Join-Path $fixture 'РЕД') -Force | Out-Null
$protectedPaths=@(
    (Join-Path $env:LOCALAPPDATA 'ReleaseBuilder\ui.json'),
    (Join-Path $env:LOCALAPPDATA 'ReleaseBuilder\profiles.json'),
    (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Выпуск документации.lnk')
)
function Get-ProtectedState {
    $state=@{}
    foreach($path in $protectedPaths){$state[$path]=if(Test-Path -LiteralPath $path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}else{'ABSENT'}}
    return $state
}
$before=Get-ProtectedState
$process=Start-Process -FilePath $Installer -ArgumentList @('/S','/TESTMODE',('/D='+$installRoot)) -WindowStyle Hidden -Wait -PassThru
if($process.ExitCode -ne 0){throw "Установка завершилась с кодом $($process.ExitCode)."}
$application=Join-Path $installRoot 'ReleaseBuilder.exe'
$expected=@('ReleaseBuilder.exe','ReleaseBuilder.ico','Удалить приложение.exe','.releasebuilder-install','.test-install','Лицензии\PDFsharp-MIT.txt','Лицензии\PdfPig-Apache-2.0.txt','Лицензии\ReleaseBuilder-MIT.txt')
foreach($name in $expected){if(-not(Test-Path -LiteralPath (Join-Path $installRoot $name) -PathType Leaf)){throw "Не установлен файл $name"}}
$actual=@(Get-ChildItem -LiteralPath $installRoot -File -Recurse)
if($actual.Count -ne $expected.Count){throw 'В установке обнаружены посторонние файлы.'}
$applicationHash=(Get-FileHash -LiteralPath $application -Algorithm SHA256).Hash
if($applicationHash -ne (Get-FileHash -LiteralPath (Join-Path $workspace 'dist\Выпуск документации\ReleaseBuilder.exe') -Algorithm SHA256).Hash){throw 'Установлена неактуальная сборка.'}
$preview=Join-Path $testRoot 'installed-app.png'
$process=Start-Process -FilePath $application -ArgumentList @('--preview',('"'+$fixture+'"'),('"'+$preview+'"')) -WindowStyle Hidden -Wait -PassThru
if($process.ExitCode -ne 0 -or -not(Test-Path -LiteralPath $preview)){throw 'Установленное приложение не открыло интерфейс.'}
# A file added by the user must survive uninstallation, even inside the app directory.
$sentinel=Join-Path $installRoot 'Пользовательский файл.txt'
[IO.File]::WriteAllText($sentinel,'Keep this user file')
$process=Start-Process -FilePath (Join-Path $installRoot 'Удалить приложение.exe') -ArgumentList '/S' -WindowStyle Hidden -Wait -PassThru
if($process.ExitCode -ne 0){throw "Удаление завершилось с кодом $($process.ExitCode)."}
$deadline=[DateTime]::UtcNow.AddSeconds(15)
while((Test-Path -LiteralPath $application) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 200}
foreach($name in $expected){if(Test-Path -LiteralPath (Join-Path $installRoot $name)){throw "После удаления остался файл приложения: $name"}}
if([IO.File]::ReadAllText($sentinel) -ne 'Keep this user file'){throw 'Удаление повредило пользовательский файл.'}
$after=Get-ProtectedState
foreach($path in $protectedPaths){if($after[$path] -ne $before[$path]){throw "Изменён защищённый файл: $path"}}
$report=[ordered]@{
    Installer=$Installer
    InstallerSha256=(Get-FileHash -LiteralPath $Installer -Algorithm SHA256).Hash
    ApplicationSha256=$applicationHash
    InstallationExitCode=0
    PayloadFiles=$expected
    InstalledApplicationStarts=$true
    UninstallationExitCode=0
    UserAddedFilePreserved=$true
    SettingsAndDesktopShortcutUnchanged=$true
    Preview=$preview
    TestDirectory=$testRoot
}
$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'verification.json') -Encoding UTF8
$report | ConvertTo-Json -Depth 5

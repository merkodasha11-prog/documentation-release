param([Parameter(Mandatory)][string]$VerificationReport)
$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$report = Get-Content -LiteralPath $VerificationReport -Raw | ConvertFrom-Json
$installer = [IO.Path]::GetFullPath($report.Installer)
$installFolder = Join-Path $env:LOCALAPPDATA 'Programs\ReleaseBuilder'
$installedExe = Join-Path $installFolder 'ReleaseBuilder.exe'
if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -ne $report.InstallerSha256) { throw 'Установщик отличается от проверенного.' }
if ((Get-FileHash -LiteralPath (Join-Path $workspace 'dist\Выпуск документации\ReleaseBuilder.exe') -Algorithm SHA256).Hash -ne $report.ApplicationSha256) { throw 'Сборка отличается от проверенной.' }
if (-not $report.InstalledApplicationStarts -or -not $report.SettingsAndDesktopShortcutUnchanged) { throw 'Установщик не прошёл проверку.' }
if (Get-CimInstance Win32_Process -Filter "Name='ReleaseBuilder.exe'" | Where-Object { $_.ExecutablePath -eq $installedExe }) {
    throw 'Сборщик открыт. Закройте установленное приложение перед обновлением. Окна пользователя автоматически не закрываются.'
}
$backup = Join-Path $workspace ('output\desktop-update-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,6))
New-Item -ItemType Directory -Path $backup | Out-Null
foreach ($name in @('ReleaseBuilder.exe','ReleaseBuilder.ico','Удалить приложение.exe','.shortcuts.ini','.releasebuilder-install')) {
    $source = Join-Path $installFolder $name
    if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination (Join-Path $backup $name) }
}
$desktopLink = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Выпуск документации.lnk'
if (Test-Path -LiteralPath $desktopLink -PathType Leaf) { Copy-Item -LiteralPath $desktopLink -Destination (Join-Path $backup 'Выпуск документации.lnk') }
$settings = @((Join-Path $env:LOCALAPPDATA 'ReleaseBuilder\ui.json'), (Join-Path $env:LOCALAPPDATA 'ReleaseBuilder\profiles.json'))
$before = @{}
foreach ($path in $settings) { $before[$path] = if (Test-Path -LiteralPath $path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } else { 'ABSENT' } }
$process = Start-Process -FilePath $installer -ArgumentList @('/S',('/D=' + $installFolder)) -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "Ошибка обновления: $($process.ExitCode). Резервная копия: $backup" }
$installedHash = (Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash
if ($installedHash -ne $report.ApplicationSha256) { throw "Установленная сборка не совпала с проверенной. Резервная копия: $backup" }
$shortcutShell = New-Object -ComObject WScript.Shell
$shortcut = $shortcutShell.CreateShortcut($desktopLink)
if ($shortcut.TargetPath -ne $installedExe -or $shortcut.Arguments) { throw 'Ярлык на рабочем столе указывает на другое приложение.' }
foreach ($path in $settings) {
    $after = if (Test-Path -LiteralPath $path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } else { 'ABSENT' }
    if ($after -ne $before[$path]) { throw "Настройки изменились во время обновления: $path" }
}
# Execute only the just-verified new build; this mode never displays native windows.
$checkDirectory = Join-Path $backup 'installed-check'
$check = Start-Process -FilePath $installedExe -ArgumentList @('--check-release-options',('"' + $checkDirectory + '"')) -WindowStyle Hidden -Wait -PassThru
if ($check.ExitCode -ne 0) { throw "Проверка установленного приложения не прошла: $checkDirectory" }
$result = [ordered]@{ InstalledApplication = $installedExe; ApplicationSha256 = $installedHash; DesktopShortcut = $desktopLink;
    SettingsPreserved = $true; BackgroundUiCheckPassed = $true; Backup = $backup; Installer = $installer }
$result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $backup 'verification.json') -Encoding UTF8
$result | ConvertTo-Json -Depth 4

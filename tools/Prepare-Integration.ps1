param([Parameter(Mandatory=$true)][string]$Request)
$ErrorActionPreference = 'Stop'
$integrationRequest = Get-Content -LiteralPath $Request -Raw | ConvertFrom-Json -AsHashtable
$integrationOriginal = $integrationRequest.Workspace.Root.TrimEnd('\')
$integrationRoot = Join-Path $env:LOCALAPPDATA ('ReleaseBuilder\Jobs\integration-' + (Get-Date -Format yyyyMMdd-HHmmss))
$integrationCopy = Join-Path $integrationRoot ('project\02_РД\' + [IO.Path]::GetFileName($integrationOriginal))
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($integrationCopy)) | Out-Null
$integrationHashes = @{}
Get-ChildItem -LiteralPath $integrationOriginal -Recurse -File | Where-Object { $_.Extension -in @('.dwg','.dst','.docx','.xlsx','.xlsm') -and -not $_.Name.StartsWith('~$') } | ForEach-Object {
    $integrationHashes[$_.FullName] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
}
Copy-Item -LiteralPath $integrationOriginal -Destination $integrationCopy -Recurse
function Convert-IntegrationPath([string]$Path) {
    if ($Path -and $Path.StartsWith($integrationOriginal+'\',[StringComparison]::OrdinalIgnoreCase)) { return $integrationCopy + $Path.Substring($integrationOriginal.Length) }
    return $Path
}
foreach ($integrationRole in @('ExpertWorkbook','SummaryWorkbook','EstimatorWorkbook','SheetSet','ReadyGraphicsPdf')) {
    $integrationRequest.Options[$integrationRole] = Convert-IntegrationPath $integrationRequest.Options[$integrationRole]
}
foreach ($integrationBlock in $integrationRequest.Options.Blocks) { $integrationBlock.Source = Convert-IntegrationPath $integrationBlock.Source }
$integrationRequest.Workspace.Root = $integrationCopy
$integrationRequest.Options.ForceGraphics = $true
$integrationRequest.Options.AcceptReadyGraphics = $false
$integrationRequestPath = Join-Path $integrationRoot 'request.json'
[IO.File]::WriteAllText($integrationRequestPath,($integrationRequest | ConvertTo-Json -Depth 100),[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $integrationRoot 'original-hashes.json'),($integrationHashes | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
[pscustomobject]@{Root=$integrationRoot;Copy=$integrationCopy;Request=$integrationRequestPath} | ConvertTo-Json -Compress

param([string]$DotnetPath)
$ErrorActionPreference = 'Stop'
if (-not $DotnetPath)
{
    $localSdk = Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
    $DotnetPath = if (Test-Path -LiteralPath $localSdk) { $localSdk } else { (Get-Command dotnet).Source }
}
& $DotnetPath run --project (Join-Path $PSScriptRoot 'tests\MTFileBrowser.Tests\MTFileBrowser.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw '核心验证失败' }
& $PSScriptRoot\build.ps1 -DotnetPath $DotnetPath
if ($LASTEXITCODE -ne 0) { throw '桌面构建失败' }
$application = Join-Path $PSScriptRoot 'src\MTFileBrowser.App\bin\Release\net10.0-windows10.0.19041.0\MTFileBrowser.exe'
$profile = Join-Path $PSScriptRoot ('artifacts\verification\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $profile -Force | Out-Null
$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
$process = Start-Process -FilePath $application -ArgumentList @('--smoke-test', '--profile', ('"' + $profile + '"')) -WindowStyle Hidden -PassThru
if (-not $process.WaitForExit(45000)) { throw ('桌面验证超时，进程号：' + $process.Id) }
$result = Join-Path $profile 'smoke-result.json'
if (-not (Test-Path -LiteralPath $result)) { throw ('桌面验证未生成结果：' + $profile) }
$report = Get-Content -LiteralPath $result -Encoding utf8 -Raw | ConvertFrom-Json
if (-not $report.success) { throw $report.error }
$report.checks
Write-Output ('桌面验证截图：' + (Join-Path $profile 'desktop-smoke.png'))

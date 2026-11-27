param([string]$Version = '10.0')
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw '请使用 PowerShell 7 或更高版本' }
$toolRoot = Join-Path $PSScriptRoot '.tools'
New-Item -ItemType Directory -Path $toolRoot -Force | Out-Null
$installer = Join-Path $toolRoot 'dotnet-install.ps1'
Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
& $installer -Channel $Version -InstallDir (Join-Path $toolRoot 'dotnet') -NoPath
if ($LASTEXITCODE -ne 0) { throw '本地开发工具下载失败' }
& (Join-Path $toolRoot 'dotnet\dotnet.exe') --version

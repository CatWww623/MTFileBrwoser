param([switch]$Publish, [string]$DotnetPath, [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts\portable'))
$ErrorActionPreference = 'Stop'
if (-not $DotnetPath)
{
    $localSdk = Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
    $DotnetPath = if (Test-Path -LiteralPath $localSdk) { $localSdk } else { (Get-Command dotnet).Source }
}
$project = Join-Path $PSScriptRoot 'src\MTFileBrowser.App\MTFileBrowser.App.csproj'
if ($Publish)
{
    & $DotnetPath publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$PSScriptRoot=/_/MTFileBrowser" -o $OutputDirectory --nologo
}
else
{
    & $DotnetPath build $project -c Release --nologo
}
if ($LASTEXITCODE -ne 0) { throw '构建失败' }
if ($Publish)
{
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE'), (Join-Path $PSScriptRoot 'README.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses') -Destination $OutputDirectory -Recurse -Force
    $assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src/MTFileBrowser.App/obj/project.assets.json') -Raw | ConvertFrom-Json
    foreach ($package in @('microsoft.netcore.app.runtime.win-x64', 'microsoft.windowsdesktop.app.runtime.win-x64'))
    {
        $key = $assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like "$package/*" } | Select-Object -First 1
        if (-not $key)
        {
            $framework = if ($package -like 'microsoft.netcore.*') { 'Microsoft.NETCore.App' } else { 'Microsoft.WindowsDesktop.App' }
            $download = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies | Where-Object { $_.name -ieq $package } | Select-Object -First 1
            if (-not $download) { throw "无法确定运行时包版本 $framework" }
            $key = "$package/$(($download.version.Trim('[', ']') -split ',')[0].Trim())"
        }
        $packagePath = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object { Join-Path $_ $key } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $packagePath) { throw "找不到运行时包 $key" }
        $id = ($package -split '\.')[1]
        Get-ChildItem -LiteralPath $packagePath -File | Where-Object { $_.Name -match '^(LICENSE(\.TXT)?|THIRD-PARTY-NOTICES\.TXT)$' } | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $OutputDirectory "licenses/$id-$($_.Name)") -Force
        }
    }
}

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $locator)) { throw 'Visual Studio Build Tools with MSBuild is required.' }
$vs = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
if (-not $vs) { throw 'MSBuild was not found.' }
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
& $msbuild (Join-Path $PSScriptRoot 'WorkstationManager.csproj') /nologo /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }

$binary = Join-Path $root 'build\windows-manager'
$dist = Join-Path $root 'dist'
$null = New-Item -Path $dist -ItemType Directory -Force
$bundle = Join-Path $dist 'WorkstationManager-Windows.zip'
$assets = @('WorkstationManager.exe', 'WorkstationManager.exe.config', 'register_codex.py') |
    ForEach-Object { Join-Path $binary $_ }
$assets += Join-Path $PSScriptRoot 'README.md'
$assets += Join-Path $root 'COMMANDS.md'
Compress-Archive -LiteralPath $assets -DestinationPath $bundle -Update
Write-Output $bundle

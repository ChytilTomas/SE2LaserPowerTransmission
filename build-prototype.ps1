# Build the wireless prototype plugin into a staging folder; deployment stays separate.
param([string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$name = 'SE2LaserPowerTransmission'
$props = Join-Path $repo 'Game2Dir.local.props'
if (-not (Test-Path -LiteralPath $props)) { throw 'Game2Dir.local.props is missing.' }
$m = [regex]::Match((Get-Content -LiteralPath $props -Raw), '<Game2Dir>([^<]+)</Game2Dir>')
if (-not $m.Success) { throw 'Game2Dir is missing from Game2Dir.local.props.' }
$game2 = $m.Groups[1].Value
$output = Join-Path $repo 'bin\Build\WirelessOnePlate'
New-Item -ItemType Directory -Force $output | Out-Null
dotnet build $repo -c $Configuration --no-restore '-p:WirelessLinkPrototype=true' "-p:Game2Dir=$game2" -o $output --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }
Write-Host "Built: $(Join-Path $output "$name.dll")"

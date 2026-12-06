# Build the wireless prototype plugin into a staging folder; deployment stays separate.
# Default: the directional funded link (primary prototype) into bin\Build\DirectionalPowerPrototype.
# -ConveyorLink builds the old conveyor-link prototype into bin\Build\WirelessOnePlate. -DirectionalPower is accepted and is the default.
param([string]$Configuration = 'Debug', [switch]$DirectionalPower, [switch]$ConveyorLink)
$ErrorActionPreference = 'Stop'
$DirectionalPower = -not $ConveyorLink
$repo = $PSScriptRoot
$name = 'SE2LaserPowerTransmission'
$props = Join-Path $repo 'Game2Dir.local.props'
if (-not (Test-Path -LiteralPath $props)) { throw 'Game2Dir.local.props is missing.' }
$m = [regex]::Match((Get-Content -LiteralPath $props -Raw), '<Game2Dir>([^<]+)</Game2Dir>')
if (-not $m.Success) { throw 'Game2Dir is missing from Game2Dir.local.props.' }
$game2 = $m.Groups[1].Value
$output = Join-Path $repo $(if ($DirectionalPower) { 'bin\Build\DirectionalPowerPrototype' } else { 'bin\Build\WirelessOnePlate' })
$flavor = if ($DirectionalPower) { '-p:DirectionalPowerPrototype=true' } else { '-p:WirelessLinkPrototype=true' }
New-Item -ItemType Directory -Force $output | Out-Null
dotnet build $repo -c $Configuration --no-restore $flavor "-p:Game2Dir=$game2" -o $output --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }
Write-Host "Built: $(Join-Path $output "$name.dll")"

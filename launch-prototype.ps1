# Launch SE2 through Steam with the deployed plugin and native mod project.
# Default: the directional funded link (primary prototype) from bin\DirectionalPowerPrototype, started directly so
# Steam's stored launch options are not appended. -ConveyorLink launches the old conveyor-link prototype from
# bin\WirelessOnePlate through Steam. -DirectionalPower is accepted and is the default.
param([switch]$EmptyWorld, [switch]$DirectionalPower, [switch]$ConveyorLink,
      [string]$DeployDir)   # an isolated deployment made with deploy-prototype.ps1 -DeployDir; the default is unchanged
$ErrorActionPreference = 'Stop'
$DirectionalPower = -not $ConveyorLink
$repo = $PSScriptRoot
$props = Join-Path $repo 'Game2Dir.local.props'
if (-not (Test-Path -LiteralPath $props)) { throw 'Game2Dir.local.props is missing.' }
$m = [regex]::Match((Get-Content -LiteralPath $props -Raw), '<Game2Dir>([^<]+)</Game2Dir>')
if (-not $m.Success) { throw 'Game2Dir is missing from Game2Dir.local.props.' }
$game2 = $m.Groups[1].Value
$gameRoot = Split-Path $game2 -Parent
$steamRoot = Split-Path (Split-Path (Split-Path $gameRoot -Parent) -Parent)
$steam = Join-Path $steamRoot 'steam.exe'
$vanilla = Join-Path $gameRoot 'GameData\Vanilla\Vanilla.vrgproj'
$deploy = if ($DeployDir) { (Resolve-Path -LiteralPath $DeployDir).Path } else { Join-Path $repo $(if ($DirectionalPower) { 'bin\DirectionalPowerPrototype' } else { 'bin\WirelessOnePlate' }) }
$plugin = Join-Path $deploy 'SE2LaserPowerTransmission.dll'
$mod = Join-Path $deploy 'Mod\LaserPowerEndpoints.vrgproj'
if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) { throw 'Space Engineers 2 is already running.' }
foreach ($path in @($steam, $vanilla, $plugin, $mod)) { if (-not (Test-Path -LiteralPath $path)) { throw "Required launch file not found: $path" } }
$game = '"-plugins:{0}" "-projectPaths:{1};{2}"' -f $plugin, $vanilla, $mod
if ($EmptyWorld) { $game += ' -startContent:EmptyWorld' }
if ($DirectionalPower) {
    # Steam -applaunch appends the user's stored Steam launch options (another plugin and mod). Start the exe
    # directly instead: SteamAppId marks it as Steam-launched, so SteamAPI.RestartAppIfNecessary does not relaunch.
    $env:SteamAppId = '1133870'
    $env:SteamGameId = '1133870'
    Start-Process -FilePath (Join-Path $game2 'SpaceEngineers2.exe') -WorkingDirectory $game2 -ArgumentList $game
    Write-Host "Launched SE2 directly (no Steam launch options) with $plugin"
    return
}
Start-Process -FilePath $steam -WindowStyle Hidden -ArgumentList ('-applaunch 1133870 ' + $game)
Write-Host 'Launched SE2 with the wireless plugin and endpoint mod.'

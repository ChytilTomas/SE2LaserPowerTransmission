# Export the native mod with the installed SDK, then deploy it beside the wireless plugin.
# Use -ContentOnly after content edits to skip plugin-file deployment; this script never builds the plugin.
# Default: the directional funded link (primary prototype), deployed to bin\DirectionalPowerPrototype only.
# -ConveyorLink deploys the old conveyor-link prototype to bin\WirelessOnePlate. -DirectionalPower is accepted and is the default.
param([switch]$ContentOnly, [switch]$ReceiverOnly, [switch]$SeparateLaunch, [switch]$DirectionalPower, [switch]$ConveyorLink,
      [string]$DeployDir, [string]$BuildDir)   # DeployDir/BuildDir: package-rc.ps1 only; the defaults are unchanged
$ErrorActionPreference = 'Stop'
$DirectionalPower = -not $ConveyorLink
$ProgressPreference = 'SilentlyContinue'
if ($ReceiverOnly) { $ContentOnly = $true }
$repo = $PSScriptRoot
$name = 'SE2LaserPowerTransmission'
$props = Join-Path $repo 'Game2Dir.local.props'
if (-not (Test-Path -LiteralPath $props)) { throw 'Game2Dir.local.props is missing.' }
$m = [regex]::Match((Get-Content -LiteralPath $props -Raw), '<Game2Dir>([^<]+)</Game2Dir>')
if (-not $m.Success) { throw 'Game2Dir is missing from Game2Dir.local.props.' }
$game2 = $m.Groups[1].Value
$gameRoot = Split-Path $game2 -Parent
$sdk = Join-Path (Split-Path $gameRoot -Parent) 'Space Engineers 2 - Mod SDK'
$builder = Join-Path $sdk 'Editor\VRage.ContentPipeline.Builder.exe'
$sourceProject = Join-Path $repo 'mod\LaserPowerEndpoints\LaserPowerEndpoints.vrgproj'
$flavor = if ($DirectionalPower) { 'DirectionalPowerPrototype' } else { 'WirelessOnePlate' }
$deploy = if ($DeployDir) { $DeployDir } else { Join-Path $repo "bin\$flavor" }
if ($SeparateLaunch) {
    if ($ContentOnly) { throw 'A separate launch requires a complete deployment.' }
    if ($DirectionalPower) { throw 'A separate launch is not supported for the directional power prototype.' }
    $deploy = Join-Path $repo ('bin\WirelessTracking-' + [guid]::NewGuid().ToString('N'))
}
$deployMod = Join-Path $deploy 'Mod'
if (-not $SeparateLaunch -and (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue)) { throw 'Close Space Engineers 2 before deploying.' }
if (-not (Test-Path -LiteralPath $builder)) { throw "SDK exporter not found: $builder" }
if (-not (Test-Path -LiteralPath $sourceProject)) { throw "Mod project not found: $sourceProject" }
if (-not $ContentOnly) {
    $build = if ($BuildDir) { $BuildDir } else { Join-Path $repo "bin\Build\$flavor" }
    $plugin = Join-Path $build "$name.dll"
    if (-not (Test-Path -LiteralPath $plugin)) { throw 'Run build-prototype.ps1 before deployment.' }
    New-Item -ItemType Directory -Force $deploy | Out-Null
    Get-ChildItem -LiteralPath $build -File | Where-Object { $_.Extension -in '.dll', '.pdb', '.json' } | Copy-Item -Destination $deploy -Force
}
if (-not $ReceiverOnly) {
    foreach ($file in 'audio.json', 'beam.json', 'wireless.json') { Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $deploy -Force }
    Copy-Item -Path (Join-Path $repo 'audio\*.wav') -Destination $deploy -Force
    if ($DirectionalPower) { Copy-Item -LiteralPath (Join-Path $repo 'directional-power.json') -Destination $deploy -Force }
}
$stage = Join-Path $env:TEMP ("LPT-EndpointExport-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    Copy-Item -Path (Join-Path (Split-Path $sourceProject -Parent) '*') -Destination $stage -Recurse -Force
    $stagedProject = Join-Path $stage 'LaserPowerEndpoints.vrgproj'
    $common = @('--project', $stagedProject, '--globalProjectDirs', (Join-Path $sdk 'GameData'), '--globalAssemblyDirs', (Join-Path $sdk 'Editor'))
    function Invoke-SdkExport([string[]]$arguments) {
        $result = & $builder @arguments 2>&1
        if ($LASTEXITCODE -eq 0) { return }
        # The SDK writes usable models but exits 301 for these prototype mesh budget warnings.
        $exitCode = $LASTEXITCODE
        $summary = @($result | ForEach-Object { [string]$_ } | Where-Object { $_ -match 'BuildingProjectComponent\[0\]' })
        $expected = '^.*warn: BuildingProjectComponent\[0\] (Processing issues detected:|Issues when processing Assets\\(TX\\LaserPowerTX|RX\\LaserPowerRX)(_Fractured|_Damaged|_Optics_Damaged|_Yoke_Damaged|_Optics|_Yoke)?\.model \([0-9a-f-]+\):|Warning: (Suggested bounding box differs too much|Model contains too many colliders|Model colliders are too complex|Model exceeded material limit|Model exceeded mesh part limit|Model does not have correct number of LODs)\b.*)$'
        $unexpected = @($summary | Where-Object { $_ -notmatch $expected })
        $errors = @($result | Where-Object { [string]$_ -match '\b(fail|error|crit):|\bError:' })
        $missingModels = @(foreach ($role in 'TX', 'RX') {
            foreach ($suffix in '', '_Fractured', '_Damaged', '_Optics', '_Yoke', '_Optics_Damaged', '_Yoke_Damaged') {
                $file = Join-Path $stage "Content\$role\LaserPower${role}$suffix.vrm"
                if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { $file }
            }
        })
        if ($exitCode -eq 301 -and $summary.Count -gt 1 -and $unexpected.Count -eq 0 -and
            $errors.Count -eq 0 -and $missingModels.Count -eq 0 -and $arguments -notcontains '--generateCaches') {
            $summary | ForEach-Object { Write-Host $_ }
            return
        }
        $result | ForEach-Object { Write-Host $_ }
        throw "SDK content export failed with exit code $exitCode."
    }
    Invoke-SdkExport $common
    Invoke-SdkExport (@($common) + @('--generateCaches', '--metadata'))
    $content = Join-Path $stage 'Content'
    if (-not (Test-Path -LiteralPath $content)) { throw 'SDK export completed without a Content folder.' }
    $deployContent = Join-Path $deployMod 'Content'
    if ($ReceiverOnly) {
        # The SDK caches describe both blocks. Only install RX output and the refreshed shared caches.
        if (-not (Test-Path -LiteralPath (Join-Path $deployContent 'TX') -PathType Container)) {
            throw 'Deploy the full endpoint mod before using -ReceiverOnly.'
        }
        foreach ($file in 'contentcache.vrb', 'definitionsets.vrb') {
            if (-not (Test-Path -LiteralPath (Join-Path $content $file) -PathType Leaf)) { throw "SDK cache missing: $file" }
        }
        Copy-Item -LiteralPath (Join-Path $content 'RX') -Destination $deployContent -Recurse -Force
        foreach ($file in 'contentcache.vrb', 'definitionsets.vrb') {
            Copy-Item -LiteralPath (Join-Path $content $file) -Destination $deployContent -Force
        }
    } else {
        New-Item -ItemType Directory -Force $deployMod | Out-Null
        Copy-Item -LiteralPath $stagedProject -Destination $deployMod -Force
        if (Test-Path -LiteralPath $deployContent) { Remove-Item -LiteralPath $deployContent -Recurse -Force }
        Copy-Item -LiteralPath $content -Destination $deployContent -Recurse -Force
    }
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "Deployed mod: $deployMod"
if ($ContentOnly) { Write-Host 'Plugin build and copy skipped.' }


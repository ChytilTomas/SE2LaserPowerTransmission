# Release candidate: Release build of the directional plugin (fault injection compiled out) with the exported mod of plugin-content\Mod,
# staged in dist\LaserPowerTransmission-v<Version>\ and zipped. Never touches bin\ deployments or any world; does not launch SE2.
param([string]$Version = '1.1.0')
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$name = 'SE2LaserPowerTransmission'
$props = Join-Path $repo 'Game2Dir.local.props'
$game2 = [regex]::Match((Get-Content -LiteralPath $props -Raw), '<Game2Dir>([^<]+)</Game2Dir>').Groups[1].Value
if (-not $game2) { throw 'Game2Dir is missing from Game2Dir.local.props.' }
$dist = Join-Path $repo 'dist'
$build = Join-Path $dist 'build-rc'
$out = Join-Path $dist "LaserPowerTransmission-v$Version"
foreach ($d in $build, $out) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
New-Item -ItemType Directory -Force $build, $out | Out-Null

dotnet build $repo -c Release --nologo -v q -p:DirectionalPowerPrototype=true -p:ReleaseCandidate=true "-p:Game2Dir=$game2" -o $build
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
# The build output is complete (DLL, Mod, sounds, settings), the same files a plugin loader gets. No export here: refresh plugin-content\Mod first.
Copy-Item (Join-Path $build '*') $out -Recurse

# Release configuration: no fault-injection switch, no extra files.
$cfgPath = Join-Path $out 'directional-power.json'
$cfg = Get-Content -LiteralPath $cfgPath -Raw | ConvertFrom-Json
$cfg.PSObject.Properties.Remove('allowFaultInjection')
$cfg | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $cfgPath -Encoding utf8
Get-ChildItem $out -File | Where-Object { $_.Extension -eq '.pdb' } | Remove-Item
foreach ($f in 'launch.cmd', 'launch.ps1', 'README.md') { Copy-Item (Join-Path $repo "release\$f") $out }
Copy-Item (Join-Path $repo 'tools\find-game.ps1') $out
Copy-Item (Join-Path $repo 'tools\0Harmony-LICENSE.txt') $out
foreach ($f in 'LICENSE', 'THIRD_PARTY_NOTICES.md') { Copy-Item (Join-Path $repo $f) $out }
Set-Content (Join-Path $out 'built-for.txt') (Get-Item (Join-Path $game2 'Game2.Simulation.dll')).VersionInfo.FileVersion -Encoding ascii

# Verify: required files, no diagnostics strings in the plugin, no leftovers.
$required = "$name.dll", '0Harmony.dll', '0Harmony-LICENSE.txt', 'directional-power.json', 'audio.json', 'beam.json', 'wireless.json',
    'launch.cmd', 'launch.ps1', 'find-game.ps1', 'README.md', 'built-for.txt', 'Mod\LaserPowerEndpoints.vrgproj',
    'Mod\Content\contentcache.vrb', 'Mod\Content\definitionsets.vrb',
    'TX_Loop.wav', 'TX_Start.wav', 'TX_Stop.wav', 'TX_Blocked.wav', 'TX_Aim_Start.wav', 'TX_Aim_Loop.wav', 'TX_Aim_Stop.wav',
    'RX_Loop.wav', 'RX_Start.wav', 'RX_Stop.wav', 'RX_Aim_Start.wav', 'RX_Aim_Loop.wav', 'RX_Aim_Stop.wav'
foreach ($r in $required) { if (-not (Test-Path -LiteralPath (Join-Path $out $r))) { throw "Package is missing $r" } }
foreach ($role in 'TX', 'RX') { if (-not (Test-Path (Join-Path $out "Mod\Content\$role\LaserPower$role.vrm"))) { throw "Package is missing the $role model" } }
$dll = [IO.File]::ReadAllBytes((Join-Path $out "$name.dll"))
$text16 = [Text.Encoding]::Unicode.GetString($dll)
foreach ($bad in 'LPT KILL', 'LPT THROW', 'LPT SKIP', 'LPT TRACE', 'FAULT INJECTION', 'allowFaultInjection') {
    if ($text16.Contains($bad)) { throw "Release plugin still contains '$bad'." }
}
if (($text16 + [Text.Encoding]::UTF8.GetString($dll)).Contains($env:USERNAME)) { throw 'Plugin DLL contains the local user name.' }
if ((Get-Content -LiteralPath $cfgPath -Raw) -match 'allowFaultInjection') { throw 'Config still has allowFaultInjection.' }
if (Get-ChildItem $out -Recurse -File | Where-Object { $_.Extension -in '.pdb', '.local', '.props' }) { throw 'Package contains debug or machine-specific files.' }
if (Select-String -Path (Join-Path $out '*.json'), (Join-Path $out '*.ps1'), (Join-Path $out '*.md') -Pattern ([regex]::Escape($env:USERNAME)) -Quiet) { throw 'Package text files contain the local user name.' }

# Hash manifest and zip (forward-slash entry names).
$files = Get-ChildItem $out -Recurse -File | Sort-Object FullName
$lines = foreach ($f in $files) { '{0}  {1}' -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLower(), $f.FullName.Substring($out.Length + 1).Replace('\', '/') }
Set-Content (Join-Path $out 'SHA256SUMS.txt') $lines -Encoding ascii
$zip = Join-Path $dist "LaserPowerTransmission-v$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($f in Get-ChildItem $out -Recurse -File) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $f.FullName.Substring($out.Length + 1).Replace('\', '/'))
    }
} finally { $archive.Dispose() }
Remove-Item $build -Recurse -Force
Write-Host "Release candidate: $out"
Write-Host "Package: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB, $($files.Count) files)"

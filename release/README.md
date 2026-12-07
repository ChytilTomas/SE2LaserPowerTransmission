# Laser Power Transmission 1.0 (release candidate 2)

Space Engineers 2 prototype (plugin and block content): a directional laser transmitter (TX) and receiver (RX) that move electrical power
between two separate static grids, 3 m to 50 km, with line of sight. Built for the game build in `built-for.txt`.

Licence: MIT (see `LICENSE`, `THIRD_PARTY_NOTICES.md`). Not tested in game as a package; see Known limitations.

A prototype is real code with the same access to your PC as any program you start. It is an experiment, not an official game feature. Run it only if you trust the sender,
and back up saves you care about.

## Start

Double-click `launch.cmd` (finds the game through Steam, starts it with the prototype and its content). If Steam is not found:
`.\find-game.ps1 -SteamDir "<folder containing steam.exe>"` once in PowerShell. Manual launch arguments:
`"-plugins:<dir>\SE2LaserPowerTransmission.dll" "-projectPaths:<game>\GameData\Vanilla\Vanilla.vrgproj;<dir>\Mod\LaserPowerEndpoints.vrgproj"`.
Logs: `%APPDATA%\SpaceEngineers2\LaserPowerTransmission\`.

## Use

Build a TX on one grid and an RX on another (Survival, static grids, both powered). Open the TX terminal, choose the RX
in the Laser Power area and press Pair. Set maximum output and optional battery protection there; the right panel shows
live link state. Balance: `directional-power.json`.

## Known limitations

- Verified in single-player Survival only. Multiplayer, dedicated servers, relays (chains of links) and large worlds
  were not tested; per-tick cost grows with the number of conveyor entities in the world (endpoints are found by a scan).
- Both endpoints must be on separate static grids; pairing needs the TX grid to supply the operating power.
- Copies and blueprints are unpaired with default settings (by design). A grid split keeps identity and pairing.
- Pairing data is stored in the block name inside the world save; renaming a block in the terminal keeps it, but removing
  the prototype leaves the marker text visible in names.
- Damage visuals, icons and block descriptions were checked by eye only; the SDK reports mesh-budget warnings
  (LOD/material counts) for the fractured models.
- Not verified in game: second-pair behaviour on a TX grid that cannot supply the requested power at load beyond the
  logged behaviour, and any game build other than the one in `built-for.txt`.

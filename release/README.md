# Laser Power Transmission 1.1.0

Space Engineers 2 prototype (plugin and block content): a directional laser transmitter (TX) and receiver (RX) that move electrical power
between two separate static grids, 3 m to 50 km, with line of sight. Built for the game build in `built-for.txt`.
Version 1.1.0: new TX and RX models, recipes, beam and sounds, damage on the moving parts. Power balance, pairing and block ids are unchanged.

Licence: MIT (see `LICENSE`, `THIRD_PARTY_NOTICES.md`). Pictures and the full documentation are in the project's README on GitHub.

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
live link state. Balance: `directional-power.json`. Beam look: `beam.json` (reloaded while the game runs).

## Status lights

Each block shows its own state on the lights built into its base, arm and head. They are separate from the beam and the endpoint lights.

| Light | Meaning |
|---|---|
| Off | Not functional: under construction, incomplete or damaged. |
| Red, blinking | Switched off in the terminal, or no electrical power. |
| Cyan | Powered and ready to pair; or paired and the heads are aligning; or the link is starting. |
| Amber | Paired, but the link cannot run: path blocked, out of range, grids or owners do not qualify, or waiting for operating power. |
| Green | Connected, power is being transmitted. |

First match wins: off, red blinking, cyan (not paired), green, amber (blocked), cyan (starting or aligning), amber (any other wait).
The info panel in the terminal gives the exact reason.

## Known limitations

- Verified in single-player Survival only. Multiplayer, dedicated servers, relays (chains of links) and large worlds
  were not tested; per-tick cost grows with the number of conveyor entities in the world (endpoints are found by a scan).
- This ZIP itself was not launched in game; code and content are those of the tested build, compiled as Release.
- Both endpoints must be on separate static grids; pairing needs the TX grid to supply the operating power.
- Copies and blueprints are unpaired with default settings (by design). A grid split keeps identity and pairing.
- Pairing data is stored in the block name inside the world save; renaming a block in the terminal keeps it, but removing
  the prototype leaves the marker text visible in names.
- The beam is drawn in the overlay pass, so it is missing from the thumbnail picture of a saved game.
- Any game build other than the one in `built-for.txt` is unverified.

# Laser Power Transmission v1.1.0

New models, a new beam, new sounds, new recipes, and damage that works on the moving parts. **Power balance, pairing and block ids are unchanged**:
blocks and pairings in existing worlds stay and take the new look. Pictures and animations are in the [README](https://github.com/ChytilTomas/SE2LaserPowerTransmission#readme).

## New

- **Transmitter and receiver redesigned**: slim pedestal, curved arm, a round laser head with a glass lens, a gold mirror dish. They use the game's own metal,
  paint and rubber materials, with warning signs, control panels, distance models and icons. Both can be repainted; new blocks start in white.
- **You can walk through the empty space beside the pedestal**; before, the whole 5 m cube was solid.
- **New beam**: one thin, sharp line with optical rings. A blocked laser shows amber dashes that lead to the obstacle.
- **New recipes** that match the models. Transmitter: 8 Heavy-duty Plate (+6 optional), 3 Motor, 2 Laser, 1 Radio-comm Module, 2 Glass, 2 Chrome Coating.
  Receiver: 8 Heavy-duty Plate (+6 optional), 2 Motor, 1 Motherboard, 1 Radio-comm Module, 12 Gold Thread, 1 Chrome Coating.
- **New sounds**: motor and brake while a head turns, power-station sounds for start, running, stop and a blocked beam.

## Fixed

- Welding a damaged block works while you stand beside it.
- Shots and explosions at the arm or head damage the block, also when parts of it are already gone.
- Bullet marks stay on the arm, head and lens while they turn.
- Arm and head stay until a block that is ground down stops working.
- A link that was running when the world was saved is running again after loading, without the start sequence.
- Builds from source (plugin loader) now include the sounds and settings. Before, they played stock game sounds.

## Tested

Game build **4.1.1.97**; other builds are unverified.

- **Live, by the author, single-player Survival:** look, paint, beam, sounds, control panels, placing, grinding and welding, damage and marks, repair, destruction,
  save and reload, blocked beam.
- **Automated:** power accounting (2,319,370 assertions), native producer path, allocation, aiming sounds, saved links, beam geometry, collision shapes,
  shots and explosions at the moving parts, game hooks, package contents.
- **Not tested live:** this ZIP itself (same content as the tested build, compiled as Release), multiplayer, dedicated servers.

## Known limitations

- Single-player Survival only. Both endpoints must be on separate static grids; one link per TX and RX.
- The beam is not shown in the thumbnail picture of a saved game.
- Unofficial prototype, not made or endorsed by Keen Software House. Run only code you trust and back up your worlds.

## Install

Download `LaserPowerTransmission-v1.1.0.zip`, verify it against `LaserPowerTransmission-v1.1.0.zip.sha256`, unzip, double-click `launch.cmd`.

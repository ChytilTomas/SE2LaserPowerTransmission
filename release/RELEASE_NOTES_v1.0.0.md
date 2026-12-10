# Laser Power Transmission v1.0.0

First stable release of the Space Engineers 2 laser power prototype. A major visual overhaul of v1.0.0-rc1: redesigned blocks,
integrated status lights and a new beam. Gameplay, balance, pairing and saves are unchanged.

## Highlights

- **Redesigned Laser Transmitter (TX):** armoured optical tube with a lit emitter lens, finned rear heat sink, gimbal yoke with service
  housings and precision elevation bearings, rotary base with service modules and grilles, wall console, radio antenna.
- **Redesigned Laser Receiver (RX):** metallic gold collector dish in an armoured segmented rim, four reinforced spokes around an open
  optical hub, vented rear shell, gimbal arms, stacked rotary base with service modules, console, radio antenna.
- **Status lights** built into both models (rim, elevation bearings, service housings, azimuth rings, base):
  off = not functional, red blinking = switched off or no power, cyan = ready / aligning / starting, amber = paired but cannot connect,
  green = connected. Full table and precedence in the README.
- **New beam and endpoint effects:** a narrow layered beam with a soft envelope and flowing plasma, light and lens flares at both
  endpoints that charge while a link starts. Tunable in `beam.json`, reloaded while the game runs.
- Five levels of detail, damaged and fractured variants, build stages, new icons, native recolouring.

## Supported game version

Built against and tested on Space Engineers 2 build **4.1.1.90** (`built-for.txt`). Other builds are unverified.

## Compatibility

All 73 asset identifiers that existed in 1.0.0-rc1 are unchanged (none removed), as are collision assets and the persistence, pairing and
electrical code, so existing blocks and pairings should keep working and take the new look.

**Automated:** funded-link accounting suite (2,319,370 assertions), native producer path, allocation (48 assertions), beam plasma maths
(20,000 cases), configuration validation, SDK export, package checks (contents, SHA256 manifest, no debug code, no local paths).
**Live (author, single-player Survival, 4.1.1.90):** the redesigned blocks, beam and endpoint effects, status lights and their colours.
**Not live-tested for this release:** this ZIP itself, loading a world saved with rc1, multiplayer, a repeat of the full live suite on 4.1.1.90.

## Known limitations

- Single-player Survival only; multiplayer, dedicated servers, relays and large worlds are untested.
- The beam is not shown in the thumbnail picture of a saved game.
- The damaged block model does not show the status lights.
- Endpoint discovery scans the world's conveyor entities every tick (cost grows with world size).
- Both endpoints must be on separate static grids; one link per TX and RX.
- Unofficial prototype, not made or endorsed by Keen Software House. Run only code you trust and back up your worlds.

## Install

Download `LaserPowerTransmission-v1.0.0.zip`, verify it against `LaserPowerTransmission-v1.0.0.zip.sha256`, unzip, double-click `launch.cmd`.

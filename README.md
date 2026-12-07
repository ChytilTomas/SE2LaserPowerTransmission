# Laser Power Transmission - a Space Engineers 2 prototype

A community **prototype** for **Space Engineers 2** (technically a plugin plus block content): directional wireless power with a **Laser Transmitter (TX)** and a **Laser Receiver (RX)** block that
move electrical power between two separate static grids over 3 m to 50 km, as long as the two dishes can see each other.

> **v1.0.0-rc1 is a release candidate.** It was developed and tested in-game in **single-player Survival** only. The
> packaged release ZIP itself was **not** launched in game; it is built from the same sources as the tested build.
> Multiplayer, dedicated servers and large worlds are untested. See [Known limitations](#known-limitations).

## Features

- Two new blocks (category *Laser Power*): TX and RX with native-style models, build stages, damage visuals, icons,
  recipes and descriptions. Dish and yoke track the partner and park when unpaired.
- Pair a TX with one RX from the terminal. Pairing, aim, output limit and battery protection survive save/load, grid
  splits, docking and merging. Copies and blueprints start unpaired.
- Line-of-sight check with a visible beam, status lights and positional audio (power-up, hum loop, power-down, blocked).
- Real, accounted power: the receiver only outputs what the transmitter was paid for; losses grow with distance
  (98 % efficiency near, 85 % at 50 km). A watchdog zeroes both ends if the link logic ever fails.
- Terminal configuration: maximum output (100 kW steps, up to 50 MW) and optional battery protection with a minimum charge.
- Info panel with link state, partner, distance, power and per-session totals.

## Blocks

| Laser Transmitter (TX) | Laser Receiver (RX) |
|:---:|:---:|
| <img src="docs/images/tx-block.png" width="300" alt="Laser Transmitter block"> | <img src="docs/images/rx-block.png" width="300" alt="Laser Receiver block"> |
| Draws power from its grid and fires the beam. | Collects the beam and feeds power into its grid. |

*Images are offline renders of the block models (parking pose), not in-game screenshots.*

## About prototypes

Like the prototypes on Keen's [Prototype Hub](https://2.spaceengineersgame.com/prototypes/), this is an experiment, **not an
official game feature** and not made, endorsed or checked by Keen Software House. It is not listed in the Hub. Expect bugs,
and expect big game updates to break it until it is rebuilt. To turn it off, start the game without the launch arguments
(for example from Steam). Removing it does not undo changes already saved in a world. Per Keen's guidance for prototypes,
share it with people you know and not through Steam Workshop or mod.io.

## Requirements

- Space Engineers 2 (Steam), built and fully tested on **4.0.0.3169** (see `built-for.txt` in the package); **4.1.1.84 is compatible** (see
  Compatibility). Other builds are unverified; a different game build may break it.
- Windows. Prototypes are real code running on your PC, unsigned and not checked by anyone: run them only if you trust the source, and back up the worlds you care about (try it in a copy of a save first).

## Installation

1. Download `LaserPowerTransmission-v1.0.0-rc1.zip` from the [Releases](../../releases) page and check it against
   `LaserPowerTransmission-v1.0.0-rc1.zip.sha256`.
2. Unzip anywhere and double-click `launch.cmd`. It finds the game through Steam and starts it with the prototype and its block content.
   If Steam is not found, run `.\find-game.ps1 -SteamDir "<folder containing steam.exe>"` once in PowerShell.
3. Manual launch (e.g. a Steam launch option):
   `"-plugins:<dir>\SE2LaserPowerTransmission.dll" "-projectPaths:<game>\GameData\Vanilla\Vanilla.vrgproj;<dir>\Mod\LaserPowerEndpoints.vrgproj"`

Logs: `%APPDATA%\SpaceEngineers2\LaserPowerTransmission\`.

## Usage

1. In Survival, build a **Laser Transmitter** on one static grid and a **Laser Receiver** on another (both need their grid's
   operating power: TX 250 kW to 2.5 MW depending on output, RX 50 kW; standby 10 kW).
2. Open the TX terminal, select the RX in the *Laser Power* area and press **Pair**. Pairing is refused if the TX grid
   cannot supply the operating power.
3. Optionally set *Max output* and enable *Battery protection* with a minimum charge.
4. Keep the path between the dishes clear. The right-hand panel shows aim, clear/blocked, distance and power.

## Configuration

`directional-power.json` next to the prototype DLL (all values have defaults; `balance` keys):

| Key | Default | Meaning |
|---|---|---|
| `minRangeMetres` / `maxRangeMetres` | 3 / 50000 | Allowed link distance |
| `maxGrossRxMW` | 50 | Largest transmitted power |
| `txStandbyKW` / `rxStandbyKW` | 10 / 10 | Standby draw |
| `rxActiveKW` | 50 | RX operating power |
| `txActiveMinKW` / `txActiveMaxKW` | 250 / 2500 | TX operating power range |
| `efficiencyNear` / `efficiencyFar` | 0.98 / 0.85 | Efficiency at minimum / maximum range |
| `startHoldSeconds`, `shutdownSeconds`, `recoveryHoldSeconds` | 1, 0.5, 5 | Start, shutdown and recovery holds |
| `defaultMinBatteryPercent`, `batteryResumeMarginPercent` | 25, 3 | Battery protection defaults |
| `minOutputKW`, `outputStepKW` | 100, 100 | Output limit range and step |

`audio.json` and `beam.json` tune sound and beam look. Changing balance values does not update the block descriptions.

## Compatibility

Single-player Survival. Built and fully tested on game build 4.0.0.3169.

**Game build 4.1.1.84 ("Grenades, Grids & Jetpacks", Dec 2026): compatible.** Validated by automated regression tests,
a game API comparison, startup validation and a successful manual in-game smoke test. This is not a full live regression retest.

Adds two blocks and a recipe/unlock set through a native content project; the
prototype code patches the game with Harmony. Not tested together with other prototypes or mods.

## Known limitations

- **Tested:** single-player Survival, two static grids, save/reload, copy/paste and blueprints, grid split, destruction, docking.
- **Not tested:** the packaged ZIP itself, multiplayer, dedicated servers, relays (chains of links), large worlds.
- Endpoints are found by scanning the world's conveyor entities every tick, so cost grows with world size.
- Pairing data is stored in the block name in the save (visible as text if the prototype is later removed).
- Both endpoints must be on separate static grids; one link per TX and RX.
- The content exporter reports mesh-budget warnings (LOD/material counts) for the fractured and damaged models.

## Planned / ideas (not promises)

- Multiplayer and dedicated server validation.
- Link chains (relays) and per-link statistics UI.
- Cheaper endpoint discovery for very large worlds.
- Copying output and battery settings with blueprints.
- Per-part damage visuals for the dish and yoke.

## Building from source

Requires the retail game, the Space Engineers 2 Mod SDK (for the mod export), .NET SDK 9+ and Node.js (model scripts only).
`Game2Dir.local.props` is created on first build. A plain `dotnet build -c Release` builds this prototype's plugin DLL
(the directional link, with name-triggered fault injection compiled out); Debug keeps the fault-injection test hooks.
`-p:WirelessLinkPrototype=true` selects the legacy conveyor-link variant. The block content is exported separately with the SDK
(`deploy-prototype.ps1`), because a DLL build alone does not include the blocks.

```powershell
./build-prototype.ps1        # prototype code, bin\Build\DirectionalPowerPrototype
./deploy-prototype.ps1       # export the mod with the SDK and deploy to bin\DirectionalPowerPrototype
./launch-prototype.ps1       # start the game with the prototype and its content
./package-rc.ps1             # release package under dist\ (fault injection compiled out)
dotnet run --project checks/FundedLink -p:Game2Dir="<Game2 dir>" -- "<Game2 dir>"   # offline regression tests
```

## Licence

[MIT](LICENSE). Third-party components: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Unofficial; not affiliated with
Keen Software House.

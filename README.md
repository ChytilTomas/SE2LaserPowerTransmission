# Laser Power Transmission - a Space Engineers 2 prototype

A community **prototype** for **Space Engineers 2** (technically a plugin plus block content): directional wireless power with a **Laser Transmitter (TX)** and a **Laser Receiver (RX)** block that
move electrical power between two separate static grids over 3 m to 50 km, as long as the two dishes can see each other.

**v1.0.0 was the first stable release; v1.0.1 is a packaging update.** v1.0.1 changes no code, gameplay or content: it ships the exported block content in the plugin build output (`Mod\`), so loaders that build from source, such as the SE2 Plugin Loader, can load the blocks. The 1.0.0 release was a complete visual overhaul of v1.0.0-rc1: redesigned TX and RX models with
integrated status lights, a new layered laser beam and endpoint effects. Power balance, pairing and saves are unchanged.
It was developed and played in **single-player Survival** only; multiplayer, dedicated servers and large worlds are untested.
See [Compatibility](#compatibility) for what was tested automatically and what was tested live, and
[Known limitations](#known-limitations).

<p align="center">
  <img src="docs/images/tx-rx-pair.png" width="900" alt="Redesigned Laser Transmitter and Laser Receiver side by side">
</p>

*Offline renders of the block models (see [About the images](#about-the-images)).*

## What is new in 1.0.0

- **Redesigned Laser Transmitter**: armoured optical tube with a lit emitter lens, finned rear heat sink, gimbal yoke with
  service housings and precision elevation bearings, rotary base with service modules, cooling grilles, a wall console and a
  small radio antenna.
- **Redesigned Laser Receiver**: a metallic gold collector dish in an armoured segmented rim, four reinforced spokes around an open
  optical hub, a vented rear shell, gimbal arms, a stacked rotary base with service modules, a console and a radio antenna.
- **Integrated status lights** on both blocks (rim, elevation bearings, service housings, azimuth rings, base). Their colour shows the
  link state; see the [status light reference](#status-lights).
- **New beam**: a narrow layered laser with a soft energy envelope and flowing plasma filaments, plus light and lens flares at both
  endpoints that charge up while a link starts. Look and brightness are tunable in `beam.json`.
- Block models have five levels of detail, damaged and fractured variants, build stages, new build-menu icons and native block recolouring.
- **No gameplay change**: balance, pairing, electrical accounting, terminal UI and audio are the same as in 1.0.0-rc1.

| Laser Transmitter (TX) | Laser Receiver (RX) |
|:---:|:---:|
| <img src="docs/images/tx-3q.png" width="420" alt="Laser Transmitter, three-quarter view"> | <img src="docs/images/rx-3q.png" width="420" alt="Laser Receiver, three-quarter view"> |
| Draws power from its grid and fires the beam. | Collects the beam and feeds power into its grid. |

## Features

- Two blocks (category *Laser Power*): TX and RX with native-style models, build stages, damage visuals, icons,
  recipes and descriptions. Dish and yoke track the partner and park when unpaired.
- Pair a TX with one RX from the terminal. Pairing, aim, output limit and battery protection survive save/load, grid
  splits, docking and merging. Copies and blueprints start unpaired.
- Line-of-sight check with a visible beam, status lights and positional audio (power-up, hum loop, power-down, blocked).
- Real, accounted power: the receiver only outputs what the transmitter was paid for; losses grow with distance
  (98 % efficiency near, 85 % at 50 km). A watchdog zeroes both ends if the link logic ever fails.
- Terminal configuration: maximum output (100 kW steps, up to 50 MW) and optional battery protection with a minimum charge.
- Info panel with link state, partner, distance, power and per-session totals.

## In game

<p align="center">
  <img src="docs/images/in-game-tx-beam.webp" width="760" alt="In-game screenshot of the redesigned Laser Transmitter firing its beam">
</p>

*In-game screenshot (single-player, game build 4.1.1.90): a transmitter firing its beam. All other images on this page are offline renders.*

## Status lights

Both blocks carry **dynamic status lights** built into the model: the dashes on the receiver's dish rim and the transmitter's rear cover and top housing, the rings around the elevation
bearings, the strips on the gimbal service housings, the azimuth motor rings and the lights on the mounting base. All of them show the
same colour at the same time, and each block shows its own state.

<p align="center">
  <img src="docs/images/status-colours.png" width="980" alt="TX (top) and RX (bottom) in every status light colour">
</p>

*Renders of the five light states. The colours are close to the in-game emissive materials; the real glow is brighter and bloomed.*

| Light | Meaning | When it shows |
|---|---|---|
| **Off** (unlit) | Not working | The block is not functional: still under construction, incomplete or damaged beyond function. |
| **Red, blinking** | No power or switched off | The block is functional but switched off in its terminal, or its grid does not supply it with electrical power. Blinks 0.5 s on, 0.5 s off, in step on every block, like the stock landing gear. |
| **Cyan** | Ready, aligning or starting | Powered and switched on, and either not paired (ready to pair), or paired and the optical heads are still turning toward each other, or the link is starting up (2.4 s). Also shown if the target is outside the head's elevation limits or the swing is blocked by a neighbouring block. |
| **Amber** | Paired but cannot connect | Paired and powered, but the link cannot run: line of sight is blocked (or cannot be checked), the endpoints are out of range (under 3 m or beyond the maximum range), the grids or owners do not qualify, or the link is waiting for operating power. |
| **Green** | Connected | The link is established and power is being transmitted. |

**Precedence.** Each block's light is chosen in this order and the first match wins: not functional (off), then switched off or
unpowered (red blinking), then no active pair (cyan), then connected (green), then blocked or unverifiable line of sight (amber), then
starting or optical alignment pending (cyan), and finally every other reason a paired link is waiting (amber). Because the two blocks
are evaluated separately, a block that is switched off blinks red while its partner shows amber (the link is waiting for it).
The exact reason for a waiting link is shown in the terminal's info panel.

| TX elevation bearing | RX elevation bearing |
|:---:|:---:|
| <img src="docs/images/status-tx-bearing.png" width="420" alt="TX elevation bearing ring and service housing lights, green"> | <img src="docs/images/status-rx-bearing.png" width="420" alt="RX elevation bearing ring and service housing lights, green"> |
| <img src="docs/images/status-tx-base.png" width="420" alt="TX base lights, green"> | <img src="docs/images/status-rx-base.png" width="420" alt="RX base lights, green"> |

*Close-ups: bearing rings, service housing strips, azimuth rings and base lights (connected state, green).*

### Status lights are not the beam lighting

The status lights are *operational indicators*: a swapped emissive material on dedicated light parts, driven by the link logic above.
They never change brightness with transmitted power. Everything else that glows is *optical illumination* and does not depend on the
light colour:

- the **cyan lens** of the transmitter and the **gold collector** of the receiver are fixed parts of the models and look the same in every state;
- the **beam** and its soft envelope, drawn between the dishes while a link is transmitting;
- the **endpoint lights and lens flares** at the TX and RX optics: the transmitter light charges up while the link starts, flashes at
  ignition and then holds a steady glow; the receiver light fades in once the link is connected. They fade out within about a third of a second after the link ends.

## Blocks and mechanics

1. In Survival, build a **Laser Transmitter** on one static grid and a **Laser Receiver** on another (both need their grid's
   operating power: TX 250 kW to 2.5 MW depending on output, RX 50 kW; standby 10 kW).
2. Open the TX terminal, select the RX in the *Laser Power* area and press **Pair**. Pairing is refused if the TX grid
   cannot supply the operating power.
3. Optionally set *Max output* and enable *Battery protection* with a minimum charge.
4. Keep the path between the dishes clear. The right-hand panel shows aim, clear/blocked, distance and power.

When a link starts, both heads turn toward each other, the transmitter charges for 2.4 s, and then beam, transfer and audio begin
together. An obstruction, a switched-off end or lost power ends the link; paired heads keep their aim and the link restarts when the
cause is gone. Unpaired heads return to their parking pose after half a second.

## About prototypes

Like the prototypes on Keen's [Prototype Hub](https://2.spaceengineersgame.com/prototypes/), this is an experiment, **not an
official game feature** and not made, endorsed or checked by Keen Software House. It is not listed in the Hub. Expect bugs,
and expect big game updates to break it until it is rebuilt. To turn it off, start the game without the launch arguments
(for example from Steam). Removing it does not undo changes already saved in a world. Per Keen's guidance for prototypes,
share it with people you know and not through Steam Workshop or mod.io.

## Requirements

- Space Engineers 2 (Steam). The v1.0.0 package is built against game build **4.1.1.90** (see `built-for.txt` in the package),
  which is the build it was tested on. Other builds are unverified; a different game build may break it.
- Windows. Prototypes are real code running on your PC, unsigned and not checked by anyone: run them only if you trust the source, and back up the worlds you care about (try it in a copy of a save first).

## Installation

1. Download `LaserPowerTransmission-v1.0.1.zip` from the [Releases](../../releases) page and check it against
   `LaserPowerTransmission-v1.0.1.zip.sha256`.
2. Unzip anywhere and double-click `launch.cmd`. It finds the game through Steam and starts it with the prototype and its block content.
   If Steam is not found, run `.\find-game.ps1 -SteamDir "<folder containing steam.exe>"` once in PowerShell.
3. Manual launch (e.g. a Steam launch option):
   `"-plugins:<dir>\SE2LaserPowerTransmission.dll" "-projectPaths:<game>\GameData\Vanilla\Vanilla.vrgproj;<dir>\Mod\LaserPowerEndpoints.vrgproj"`

Logs: `%APPDATA%\SpaceEngineers2\LaserPowerTransmission\`.

**Upgrading from 1.0.0-rc1:** unzip the new package and launch with it. Existing worlds keep their blocks and pairings; the blocks
take the new look.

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

`audio.json` tunes sound. `beam.json` tunes the beam look (core, halo, envelope and plasma widths, colours and opacity, and the
endpoint light and flare strength); changes are picked up while the game runs, and an invalid file is ignored (the previous settings stay). Changing balance values does not update the block descriptions.

## Compatibility

Single-player Survival. This is what was checked, kept apart by how it was checked.

**Automated checks (run for this release, against game build 4.1.1.90).**
- Electrical regression suites: funded-link accounting (2,319,370 assertions), native producer/consumer path, allocation (48 assertions): all pass.
- Beam plasma maths check (20,000 random cases): pass.
- The balance, audio, beam and wireless configuration files parse and validate.
- Content: all 73 asset identifiers that existed in 1.0.0-rc1 (blocks, models, collision shapes, icons, materials) are unchanged, none was
  removed, collision assets and block definitions keep their identities; the SDK export succeeds with only the known "suggested bounding box" warning.
- Package: required files, SHA256 manifest, no debug or fault-injection code, no machine-specific paths.
- The plugin starts on 4.1.1.90 to the main menu with all features active and no changed game members (startup validation).

**Live-tested by the author, single-player Survival.**
- The redesigned TX and RX, the new beam and endpoint effects, the status lights and their colours (including blinking red when
  power is cut), the consoles and the antennas, in game on 4.1.1.90.
- Earlier, on 4.0.0.3169: a 21-case live suite (pairing, save/reload, copy/paste and blueprints, grid split, destruction, docking,
  power accounting). The electrical and persistence code is unchanged since then and since 1.0.0-rc1. On 4.1.1.84 a manual smoke test passed.

**Not tested live for this release:** the packaged ZIP itself, loading a world saved with 1.0.0-rc1 (compatibility rests on the unchanged
identifiers and persistence code), repeating the full live suite on 4.1.1.90, multiplayer.

Adds two blocks and a recipe/unlock set through a native content project; the
prototype code patches the game with Harmony. Not tested together with other prototypes or mods.

## Known limitations

- **Tested:** single-player Survival, two static grids (see [Compatibility](#compatibility) for the details).
- **Not tested:** the packaged ZIP itself, multiplayer, dedicated servers, relays (chains of links), large worlds.
- The beam is drawn in the game's overlay pass, so it does **not** appear in the thumbnail picture of a saved game.
- Endpoints are found by scanning the world's conveyor entities every tick, so cost grows with world size.
- Pairing data is stored in the block name in the save (visible as text if the prototype is later removed).
- Both endpoints must be on separate static grids; one link per TX and RX.
- The damaged block model does not show the status lights.
- The content exporter reports mesh-budget warnings (suggested bounding box) for the fractured and damaged models.

## Planned / ideas (not promises)

- Multiplayer and dedicated server validation.
- Link chains (relays) and per-link statistics UI.
- Cheaper endpoint discovery for very large worlds.
- Copying output and battery settings with blueprints.
- Per-part damage visuals for the dish and yoke.
- Beam in save thumbnails.

## About the images

The model images are renders from `tools/model-preview` (a small browser renderer that draws the actual exported model geometry
with the game's block textures, an approximation of the game's lighting, so metal and dark parts look more contrasty than in game).
The status colour chart uses the same renderer. The screenshot in *In game* is a real game screenshot.
Concept sketches used during the design are not included.

## Building from source

Requires the retail game, the Space Engineers 2 Mod SDK (for the mod export), .NET SDK 9+ and Node.js (model scripts only).
`Game2Dir.local.props` is created on first build. A plain `dotnet build -c Release` builds this prototype's plugin DLL
(the directional link, with name-triggered fault injection compiled out); Debug keeps the fault-injection test hooks.
`-p:WirelessLinkPrototype=true` selects the legacy conveyor-link variant. The block content is exported separately with the SDK
(`deploy-prototype.ps1`), because a DLL build alone does not include the blocks. The exported result is committed in `plugin-content/Mod` and copied next to the DLL as `Mod\` on every build, so a plain `dotnet build` output (for example from the SE2 Plugin Loader) carries the blocks; after a content change, refresh `plugin-content/Mod` from `bin\<flavor>\Mod`. The launcher must pass `Mod\LaserPowerEndpoints.vrgproj` in `-projectPaths`, as `launch.cmd` does. The block models are generated by
`mod/make-transmitter.cjs` and `mod/make-receiver.cjs`.

```powershell
./build-prototype.ps1        # prototype code, bin\Build\DirectionalPowerPrototype
./deploy-prototype.ps1       # export the mod with the SDK and deploy to bin\DirectionalPowerPrototype
./launch-prototype.ps1       # start the game with the prototype and its content
./package-rc.ps1 -Version 1.0.1   # release package under dist\ (fault injection compiled out)
dotnet run --project checks/FundedLink -p:Game2Dir="<Game2 dir>" -- "<Game2 dir>"   # offline regression tests
```

## Licence

[MIT](LICENSE). Third-party components: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Unofficial; not affiliated with
Keen Software House.

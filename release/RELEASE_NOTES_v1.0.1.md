# Laser Power Transmission v1.0.1

Packaging update. **No change to code, gameplay, models, effects or save compatibility** from v1.0.0.

- The exported block content (`Mod\LaserPowerEndpoints.vrgproj` and `Mod\Content`) is now committed in the repository (`plugin-content/Mod`)
  and copied next to the plugin DLL by `dotnet build`. Loaders that build the plugin from source, such as the SE2 Plugin Loader, can then
  find and load the TX/RX blocks. Before this, a source build had the DLL only, and a world with the blocks failed to load
  ("Couldn't find the project 2f2b87c9-...").
- The release ZIP is the v1.0.0 package with the version in its text updated; the plugin DLL and the content are byte-identical.
- Game build: 4.1.1.90. Known limitations are unchanged (see the README and the v1.0.0 notes).

The loader must pass `Mod\LaserPowerEndpoints.vrgproj` in `-projectPaths`. `launch.cmd` in the ZIP does.

Install: download `LaserPowerTransmission-v1.0.1.zip`, verify it against `LaserPowerTransmission-v1.0.1.zip.sha256`, unzip, double-click `launch.cmd`.

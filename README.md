# OurWorld

OurWorld brings real-world geography to RimWorld 1.7. Generate Earth, choose a latitude and longitude, and use OpenStreetMap packs to turn real streets, building footprints, and water into playable colony maps.

- [Build and GIS data guide](tools/README.md)
- [In-game map download guide](EarthGIS/README.txt)
- [Data credits](EarthGIS/Data/CREDITS.txt)

## Build from source

On Windows, install the .NET 10 SDK and RimWorld 1.7 with Harmony. From the repository root, run:

```powershell
./tools/Build.ps1 -Game 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld' -Harmony 'C:\path\to\Harmony\1.7\Assemblies\0Harmony.dll'
```

Copy the resulting **EarthGIS** folder into **RimWorld/Mods**, then enable Harmony and OurWorld. This checkout includes the global map data. Use **Options → Mod Options → OurWorld** to download local data, or build packs with the tools in this repository. The Windows downloader requires Python 3.11 or newer.

# OurWorld for RimWorld 1.7

Earth mode generates a real-world globe on RimWorld's existing world grid, with geographic labels and a sparse highway network worldwide. An optional regional pack adds local streets, building outlines, water, and visible overhead power infrastructure. The game reads the installed data offline.

## Install and play

1. Use RimWorld **1.7** and subscribe to [Harmony for RimWorld](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077).
2. If installing manually, extract the OurWorld ZIP into **RimWorld/Mods**. Keep one enabled copy of the mod. The local development install may still use the directory name **EarthGIS** to retain its saved mod settings.
3. Enable Harmony and OurWorld in **Mods** and restart if prompted.
4. Open **Options → Mod Options → OurWorld**. Choose an area and select **Download and index**. The Workshop release includes the global basemap and detailed OpenStreetMap packs for Ohio, Hawaii, and Rhode Island. Download other areas as needed. **Read map download guide** opens the included README directly in the game.
5. To play a bundled pack or a newly indexed area, start a new colony with **Generate Earth (100% coverage)** enabled. Use **Set map coordinates** at the top left of the starting-site screen to select your downloaded area. **Download GIS areas** opens the OurWorld settings from that screen. For a quick test, select D.C. and index a 2 km window at latitude **38.905**, longitude **-77.039**.

OurWorld uses the package ID `ourworld.gis`. Start a new world with this release. Saves from earlier versions are unsupported.

With **Generate Earth** selected, **Real-world biome** applies modern climate classes to the globe and uses regional land cover to guide vegetation and soften gravel on suitable ground. RimWorld still generates normal fertility patches and terrain variation. It starts off for new worlds and for saves created before the setting was added. Mapped ponds, elevation, roads, and buildings are available in either setting. Where a hydrography source fully covers the colony window, mapped water defines the local shoreline and pond layout.

**Earth factions** selects world powers and regional blocs or multinational corporations in a new Earth world. Each new Earth world samples locations from about 7,400 real cities and corporate sites. Political settlements spread across eligible land within each bloc. The former Western Balkans roster is part of United Kingdom & Other Europe. The corporate roster targets eleven settlements on each inhabited continent, plus one or two at real Antarctic research stations. Site assignments there are fictional. No city is mandatory, and the same seed reproduces the same selection. The game seed assigns two allies and three enemies as fictional starting relations. In corporate worlds with Odyssey, SpaceX runs the normal orbital trader faction as well as its surface sites. A generated settlement map uses GIS when the pinned regional data provides a reachable building. Other sites use RimWorld's faction-base generator. Use **Enter settlement map** from a caravan to visit a nonhostile site. Trading and attacking use RimWorld's usual world-map actions.

A 250-cell colony map represents approximately 250 × 250 metres. World tiles cover a much larger area. Earth mode preserves RimWorld's gameplay and land climate, while coastlines, major lakes, elevation and hills follow the bundled basemap. Local water comes from mapped water polygons. Buildings use footprints with walls and entrances where they fit. Power corridors and poles are scenery. Encounter maps use RimWorld's usual generation.

Through roads use nominal widths of ten cells for major roads and six for other streets. Mapped sidewalks are three cells wide. Crossings, links, driveways, alleys, and doorstep walks keep their narrower widths. Roads and parking use vanilla ancient concrete. Separately mapped sidewalks use concrete and are drawn over roads. Building walls and floors are drawn over both, closing gaps where drive-through lanes overlap footprints. Entrances use the middle of a usable wall facing the nearest mapped street or parking lot, with a usable exterior wall as a fallback.

**Generate building interiors** defaults to on for new Earth worlds. It adds seeded rooms, sparse vanilla furniture, and supported roofs to enclosed GIS buildings. Interior partitions run parallel or perpendicular to the longest exterior wall, with stepped walls for angled footprints. Building-use tags guide the layout when present. Older packs work with footprint-based layouts. Older saves start with interiors off, and already generated maps keep their layouts. Steam geysers can generate outdoors, and their full occupied area must clear mapped building footprints even when interiors are disabled.

Street details generate on GIS colony and faction settlement maps. Exterior walls have power conduits, streets have hidden mains, and nearby buildings connect by service branches. Wire a generator to the network to power the vanilla floodlights. Previously saved Earth GIS streetlights load as floodlights. Switches can disconnect individual branches. Doors get short concrete paths to a sidewalk or verge, and streetlights and hydrants use OpenStreetMap points where available. Older pack revisions still support procedural fixtures.

OpenStreetMap facade and floor material tags drive building finishes where available. Untagged buildings use footprint size, shape, and building use. Small houses get timber and old wood flooring, shops can get masonry and tile, and large industrial footprints tend toward masonry and concrete. Brick and concrete facades use the closest vanilla wall materials.

Globe labels favor larger regions and leave more room between nearby land and lake names. All five Great Lakes keep their labels.

On an Earth world, use **GIS coverage** in the top-left OurWorld panel to highlight land tiles by coverage at their centers. Green means an installed OpenStreetMap pack indexes a local chunk there. Amber means the center is within a pack outline without an indexed chunk. Unshaded land is outside installed OpenStreetMap coverage. The overlay uses the pack index, so exact buildings, streets, and water depend on the chosen colony window.

Diagonal walls fill gaps outward from building footprints. Detached buildings that crowd each other on the grid can shift by up to two cells to leave a clear gap. Adjoining footprints share a wall and keep separate entrances where there is space. New GIS colonies in the supplied Buffalo-area and Ohio elevation coverage use USGS 3DEP ground elevations to guide the vanilla rock and roof generator. Imported building sites, roads, water, and a two-cell buffer are cleared of natural stone. Vanilla ruin scatter, including the Biotech starting-map exostrider, is skipped on GIS colonies. Where no local elevation block is available, the game uses its usual elevation outside the protected sites.

Restart RimWorld after updating the mod. Generate a new Earth world to see the new labels and highways. Use the updated Buffalo and Ohio packs in new Earth worlds for sidewalks, parking polygons and service-road widths. Keep previous pack directories alongside the updates when older saves have pinned them.

Earth saves can pick up packs for new regions when generating a colony. Each pack ID is pinned to the first version used in that save. Keep that version for future maps in its region. When an unpinned tile center is empty, the mod can choose mapped detail within 3 km and within the same world tile. Explicit pins keep their coordinates. An uncovered site or a missing or unreadable pack uses the vanilla local generator, with a reason in the player log.

## Build another data pack

Open **Options → Mod Options → OurWorld** to download and index a region in the background. Choose a state or D.C. For a smaller installed pack, enable **Index only a local window** and enter a latitude, longitude, and width. Geofabrik still supplies the full region download. Python 3.11 or newer is required on Windows. On the first import, the tool installs its Python dependencies into an isolated environment in the RimWorld profile.

Use **Bookmark name** and **Save current coordinates** to store a named pin. **Saved coordinates** fills in the latitude and longitude again. Bookmarks persist across game restarts and are shared by saves in the same RimWorld profile.

Downloaded packs are stored under **EarthGIS/Packs** in the RimWorld save-data folder. If the folder is unavailable, the Windows importer also tries **%LOCALAPPDATA%/OurWorld/Packs**. The import status reports the destination. They appear in the GIS coverage overlay and can be used for new colony maps in existing Earth worlds. The world-road summary is applied on new world generation. Finished maps are unchanged. The downloaded extract is temporary and is removed after indexing.

Install Python 3.11 or later and run the following commands from the tools directory. Download the desired PBF from the [Geofabrik U.S. index](https://download.geofabrik.de/north-america/us/index.html), which lists all 50 states and D.C.

    py -m pip install -r requirements.txt
    py build_pack.py .\ohio.osm.pbf .\EarthGIS-Ohio --us-state ohio --source https://download.geofabrik.de/north-america/us/ohio/index.html

The importer reads coverage bounds and snapshot date from the extract header. Supply **--bounds WEST SOUTH EAST NORTH** to limit the import to a smaller window and **--snapshot YYYY-MM-DD** for a source without a snapshot timestamp. For a region that straddles the antimeridian, import the west and east portions separately with unique pack IDs and explicit bounds. Use **--id your-region** for a non-U.S. extract. Large imports need additional disk space for a temporary index.

Move the completed pack directory into the mod's **Packs** directory. The same format works anywhere on Earth when an OpenStreetMap extract is available. Use the matching Geofabrik .poly file with `--coverage-poly` to record the extract outline and clip world roads to it. Without the outline, coverage uses the declared rectangle. The game can use a healthy overlapping pack if another pack fails validation. The presence and precision of individual features follows the source.

Use a dated Geofabrik snapshot if the latest URL is unavailable. The importer reports feature counts and supports `--location-index disk` for builds constrained by RAM. Disk indexing uses extra temporary storage and can take longer.

The U.S. expansion archive contains the November 20, 2026 extracts for D.C., Hawaii, Rhode Island, and New Mexico. These packs add OpenStreetMap features. The regional elevation, land-cover, and hydrography supplements are separate datasets and are outside the base Workshop download.

| Sample site | Latitude | Longitude |
| --- | ---: | ---: |
| Washington, D.C. | 38.904 | -77.033 |
| Honolulu | 21.310 | -157.857 |
| Providence riverfront | 41.8245 | -71.409 |
| Albuquerque | 35.085 | -106.650 |

Verify every file checksum and rasterize a sample window with the .NET 10 smoke runner.

    dotnet run --project Tests/Smoke.csproj -- --pack ./EarthGIS-WashingtonDC -77.033 38.904


### Pack format

The manifest starts with EGP6 for new OSM imports. EGP1 through EGP5 remain readable. The header is followed by pack ID, snapshot date, source, bounds and tab-separated file names and SHA-256 digests. The independently compressed files use a 0.05° WGS84 grid. The legacy roads.gz summary remains in the pack format. Each gzip stream starts with EGF1. Records contain a one-byte kind, a signed little-endian 64-bit OSM-derived ID, an unsigned 16-bit path count, and paths encoded as unsigned 32-bit vertex counts and signed 32-bit longitude and latitude pairs in units of 10⁻⁷ degrees. Kinds 1 through 6 represent buildings, water, major roads, other roads, power lines and poles. Kinds 9 through 15 represent sidewalks, service roads, parking areas, driveways, streetlights, fire hydrants, and pedestrian crossings or links. Streetlights and hydrants encode one point. Buildings, water and parking encode an outer ring followed by holes. In EGP3 and later, a building geometry record includes one use byte after its paths. In EGP6, it also includes wall and floor material bytes. Zero means unspecified for either material byte. Values 0–5 represent unknown, residential, commercial, industrial or storage, civic, and accessory buildings. A kind with its high bit set and zero paths points to a shared geometry file for that kind and ID and carries no use byte. The runtime deduplicates by kind and ID. New worlds choose a single snapshot per pack ID and prefer the higher schema for the same snapshot date.

## Build the assembly and basemap

To rebuild faction locations, run `py build_factions.py admin0-countries.zip populated-places.zip ../EarthGIS` with the same Natural Earth 50m admin-0 source as the atlas and the [Natural Earth 10m populated places](https://www.naturalearthdata.com/downloads/10m-cultural-vectors/10m-populated-places/) archive. The script writes the faction definitions, the site catalog, and a compact region raster. Site records include source links. Corporate cloud, manufacturing, and launch regions use representative locations for fictional game settlements.

Run **Build.ps1** with the game directory and the RimWorld 1.7 version of **0Harmony.dll**. The script uses the installed .NET 10 reference assemblies and places the compiled DLL in **../EarthGIS/Assemblies** by default. The runtime requires no Python or GIS libraries.

    .\Build.ps1 -Game 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld' -Harmony 'C:\path\to\Harmony\1.7\Assemblies\0Harmony.dll'

To rebuild the basemap, download [Natural Earth land](https://naturalearth.s3.amazonaws.com/50m_physical/ne_50m_land.zip), [Natural Earth lakes](https://naturalearth.s3.amazonaws.com/50m_physical/ne_50m_lakes.zip), and the [NOAA ETOPO 2022 global 60-arc-second surface elevation GeoTIFF](https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/60s/60s_surface_elev_gtif/ETOPO_2022_v1_60s_N90W180_surface.tif). Pass them in that order to **build_basemap.py** followed by **../EarthGIS/Data/earth.bin**. The bundled basemap is a 0.25° grid of land and water classes and averaged elevation.

Use **build_atlas.py** to rebuild the worldwide labels and roads. Pass the output data directory followed by Natural Earth's 10m roads, 50m admin-0 countries, 50m admin-1 with lakes, 50m physical region polygons, 50m marine region polygons, and 50m lakes. The road builder selects the two most prominent ranks of major highways. [Cultural datasets](https://www.naturalearthdata.com/downloads/10m-cultural-vectors/) · [Physical datasets](https://www.naturalearthdata.com/downloads/50m-physical-vectors/)

Use **build_elevation.py** to create local terrain blocks. Place 3DEP 1-arc-second GeoTIFFs in one directory with names such as **n43w079.tif**, then pass that directory, the mod's **Data/Elevation** directory, and **--bounds WEST SOUTH EAST NORTH**. Use **--side 900** for 1-arc-second sampling or the default **--side 450** for a smaller 2-arc-second raster. The runtime loads only blocks intersecting the map. [USGS 3DEP](https://data.usgs.gov/datacatalog/data/USGS%3A35f9c4d4-b113-4c8d-8691-47c428c29a5b)

Use **build_land.py climate** to convert the Beck et al. 1991–2020 WGS84 class GeoTIFF to **Data/climate.gz**. Use **build_land.py cover** with a directory of ESA WorldCover 2021 v200 tiles named by their southwest corners, such as **N42W081.tif**, output **Data/land-cover.zip**, and one **--bounds WEST SOUTH EAST NORTH** per region. The regional archive stores independent 0.05° blocks with approximately 20–28 m sampling in Buffalo and Ohio. Woodland stays vegetated, open fields stay clear, and wetlands use muddy ground. [Climate GeoTIFF](https://data.naturalcapitalalliance.stanford.edu/dataset/sts-b04939b0df93eb3f4305a065933c66122a0edc6fa425b157b99aa7b4b4446d20) · [ESA WorldCover](https://esa-worldcover.org/en/data-access)

Use **build_hydro.py** with a USGS high-resolution NHD state geodatabase, its matching OSM pack, an output directory under **Data/Hydro**, and **--id** and **--snapshot** values. The compiler uses the OSM pack's bounds and retains USGS lake, pond, and reservoir polygons where they do not overlap an OSM water body. The game renders very small mapped ponds and keeps dry islands and holes where they fit the grid. [USGS National Hydrography](https://www.usgs.gov/national-hydrography/access-national-hydrography-products)

## Run the data smoke tests

    py build_pack.py Tests/fixture.osm synthetic --id synthetic --snapshot 2026-01-01 --source synthetic --bounds -83.1 39.9 -82.9 40.1
    dotnet run --project Tests/Smoke.csproj -- synthetic path/to/EarthGIS-Ohio ../EarthGIS/Data/Elevation ../EarthGIS/Data

The tests check chunk deduplication, courtyards, roads, poles, deterministic rasterization, missing coverage and checksum rejection. With the Ohio pack, they also check Columbus, a rural road, and shared Lake Erie geometry.

Windows runtime checks used RimWorld 1.7.5014 with Harmony and Royalty, Biotech, Anomaly, and Odyssey. The test generated 877 geographic labels and 7,762 visible highway links. It found highways in Europe and roads in 66 of 148 land tiles in the Ohio test window. A Columbus colony generated with GIS walls and doors and a walkable start. Its buildings, attribution, and coordinate pin survived reloading with the Ohio pack detached. A new colony then used vanilla generation.

## Data credits

Regional data © OpenStreetMap contributors, distributed under [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/). The Ohio pack contains a transformed Geofabrik extract with source attribution in its manifest. [OpenStreetMap copyright](https://www.openstreetmap.org/copyright)

The global land and lake data are from Natural Earth. Global elevation is from NOAA NCEI's ETOPO 2022 Global Relief Model. [Natural Earth terms](https://www.naturalearthdata.com/about/terms-of-use/) · [NOAA ETOPO](https://www.ncei.noaa.gov/products/etopo-global-relief-model)


using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.BaseGen;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace EarthGIS
{
    internal static class WorldGeography
    {
        internal static Vector3 Direction(GeoPoint point)
        {
            const double rad = Math.PI / 180;
            double lat = point.Lat * rad, lon = point.Lon * rad;
            return new Vector3((float)(Math.Cos(lat) * Math.Sin(lon)),
                (float)Math.Sin(lat), (float)(-Math.Cos(lat) * Math.Cos(lon)));
        }

        internal static double Score(GeoPoint a, GeoPoint b)
        {
            const double rad = Math.PI / 180;
            return Math.Sin(a.Lat * rad) * Math.Sin(b.Lat * rad) +
                Math.Cos(a.Lat * rad) * Math.Cos(b.Lat * rad) * Math.Cos((a.Lon - b.Lon) * rad);
        }

        internal static bool Contains(PlanetTile tile, GeoPoint point)
        {
            Vector3 direction = Direction(point);
            WorldGrid grid = Find.WorldGrid;
            var vertices = new List<Vector3>(6);
            grid.GetTileVertices(tile, vertices);
            Vector3 center = grid.GetTileCenter(tile);
            for (int i = 0; i < vertices.Count; i++)
            {
                Vector3 plane = Vector3.Cross(vertices[i], vertices[(i + 1) % vertices.Count]);
                float sign = Vector3.Dot(plane, center) < 0 ? -1 : 1;
                if (Vector3.Dot(plane, direction) * sign < -1e-6f) return false;
            }
            return vertices.Count >= 3;
        }

        internal static PlanetTile Nearest(GeoPoint point)
        {
            PlanetTile nearest = PlanetTile.Invalid;
            double highest = -2;
            foreach (Tile tile in Find.WorldGrid.Tiles)
            {
                double score = Score(EarthMod.Center(tile.tile), point);
                if (score <= highest) continue;
                highest = score;
                nearest = tile.tile;
            }
            if (!nearest.Valid || Contains(nearest, point)) return nearest;
            var neighbors = new List<PlanetTile>(8);
            Find.WorldGrid.GetTileNeighbors(nearest, neighbors);
            foreach (PlanetTile neighbor in neighbors)
                if (Contains(neighbor, point)) return neighbor;
            return nearest;
        }
    }

    public sealed class SurfaceStep : WorldGenStep
    {
        public override int SeedPart => 196218437;

        public override void GenerateFresh(string seed, PlanetLayer layer)
        {
            if (!EarthMod.Generating || layer != Find.WorldGrid.Surface) return;
            byte[] raster = File.ReadAllBytes(Path.Combine(EarthMod.Root, "Data", "earth.bin"));
            using var input = new BinaryReader(new MemoryStream(raster));
            if (Encoding.ASCII.GetString(input.ReadBytes(4)) != "EGB1")
                throw new InvalidDataException("Earth basemap header.");
            int width = input.ReadUInt16(), height = input.ReadUInt16();
            if (width < 2 || height < 2 || raster.Length != 8 + (long)width * height * 3)
                throw new InvalidDataException("Earth basemap dimensions.");
            var ocean = DefDatabase<BiomeDef>.GetNamed("Ocean");
            var lake = DefDatabase<BiomeDef>.GetNamed("Lake");
            var normal = DefDatabase<BiomeDef>.GetNamed("TemperateForest");
            var cold = DefDatabase<BiomeDef>.GetNamed("Tundra");
            var tropical = DefDatabase<BiomeDef>.GetNamed("TropicalRainforest");
            var ice = DefDatabase<BiomeDef>.GetNamed("IceSheet");
            ClimateGrid climate = null;
            if (EarthMod.GeneratingRealBiome)
            {
                try { climate = new ClimateGrid(Path.Combine(EarthMod.Root, "Data", "climate.gz")); }
                catch (Exception error) when (EarthMod.DataError(error))
                { Log.Warning("[Earth GIS] Climate data unavailable: " + error.Message); }
            }
            var biomes = DefDatabase<BiomeDef>.AllDefsListForReading.ToDictionary(def => def.defName);
            foreach (Tile tile in Find.WorldGrid.Tiles)
            {
                bool wasWater = tile.WaterCovered;
                GeoPoint p = EarthMod.Center(tile.tile);
                int x = Math.Clamp((int)((p.Lon + 180) * width / 360), 0, width - 1);
                int y = Math.Clamp((int)((90 - p.Lat) * height / 180), 0, height - 1);
                int index = 8 + (y * width + x) * 3;
                int surface = raster[index];
                int Elevation(int offset) => (short)(raster[offset + 1] | raster[offset + 2] << 8);
                int elevation = Elevation(index);
                tile.elevation = surface == 0 ? Math.Min(-1, elevation) : Math.Max(1, elevation);
                if (surface != 1)
                {
                    tile.PrimaryBiome = surface == 2 ? lake : ocean;
                    tile.hilliness = Hilliness.Flat;
                    continue;
                }
                if (wasWater)
                    tile.PrimaryBiome = tile.temperature < -15 ? ice : tile.temperature < 0 ? cold :
                        tile.temperature > 23 && tile.rainfall > 1400 ? tropical : normal;
                if (climate?.BiomeAt(p) is string biome && biomes.TryGetValue(biome, out BiomeDef actual))
                    tile.PrimaryBiome = actual;
                int east = 8 + (y * width + (x + 1) % width) * 3;
                int south = 8 + (Math.Min(y + 1, height - 1) * width + x) * 3;
                int relief = Math.Max(raster[east] == 1 ? Math.Abs(elevation - Elevation(east)) : 0,
                    raster[south] == 1 ? Math.Abs(elevation - Elevation(south)) : 0);
                tile.hilliness = relief >= 450 ? Hilliness.Mountainous :
                    relief >= 220 ? Hilliness.LargeHills : relief >= 85 ? Hilliness.SmallHills : Hilliness.Flat;
            }
            EarthWorld state = EarthMod.State;
            state.Enabled = true;
            state.RealBiome = EarthMod.GeneratingRealBiome;
            state.Interiors = EarthMod.GeneratingInteriors;
            state.Bind(EarthMod.Discover());
        }
    }

    public sealed class RoadStep : WorldGenStep
    {
        public override int SeedPart => 196218438;

        public override void GenerateFresh(string seed, PlanetLayer layer)
        {
            var state = EarthMod.State;
            var grid = Find.WorldGrid;
            if (state?.Enabled != true || layer != grid.Surface) return;
            var roadDef = DefDatabase<RoadDef>.GetNamed("StoneRoad");
            var centers = new Vector3[grid.TilesCount];
            var neighbors = new List<PlanetTile>(8);
            var edges = new HashSet<(int, int)>();
            var bins = new Dictionary<(int, int), PlanetTile>();
            (int, int) Bin(GeoPoint p) => ((int)Math.Floor(p.Lon / 4), (int)Math.Floor(p.Lat / 4));
            foreach (Tile tile in grid.Tiles)
            {
                GeoPoint center = EarthMod.Center(tile.tile);
                centers[tile.tile.tileId] = WorldGeography.Direction(center);
                bins.TryAdd(Bin(center), tile.tile);
            }
            using var input = new BinaryReader(new GZipStream(
                File.OpenRead(Path.Combine(EarthMod.Root, "Data", "highways.gz")), CompressionMode.Decompress));
            if (Encoding.ASCII.GetString(input.ReadBytes(4)) != "EGH1")
                throw new InvalidDataException("Invalid global highway layer.");
            while (true)
            {
                int first = input.BaseStream.ReadByte();
                if (first < 0) break;
                int count = first | input.ReadByte() << 8 | input.ReadUInt16() << 16;
                if (count < 2 || count > 100000) throw new InvalidDataException("Invalid highway path.");
                GeoPoint ReadPoint() => new GeoPoint(input.ReadInt32() / 1e5, input.ReadInt32() / 1e5);
                GeoPoint a = ReadPoint();
                if (!bins.TryGetValue(Bin(a), out PlanetTile current)) current = 0;
                current = Nearest(a, current);
                for (int i = 1; i < count; i++)
                {
                    GeoPoint b = ReadPoint();
                    double dx = GeoPoint.Wrap(b.Lon - a.Lon), dy = b.Lat - a.Lat;
                    int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / 0.08));
                    for (int s = 1; s <= steps; s++)
                    {
                        var point = new GeoPoint(GeoPoint.Wrap(a.Lon + dx * s / steps), a.Lat + dy * s / steps);
                        PlanetTile next = Nearest(point, current);
                        if (next == current) continue;
                        if (grid.IsNeighbor(current, next) && !grid[current].WaterCovered && !grid[next].WaterCovered &&
                            edges.Add((Math.Min(current.tileId, next.tileId), Math.Max(current.tileId, next.tileId))))
                            grid.OverlayRoad(current, next, roadDef);
                        current = next;
                    }
                    a = b;
                }
            }
            Log.Message($"[Earth GIS] Mapped {edges.Count} global highway links.");

            PlanetTile Nearest(GeoPoint point, PlanetTile start)
            {
                Vector3 direction = WorldGeography.Direction(point);
                float best = Vector3.Dot(direction, centers[start.tileId]);
                while (true)
                {
                    PlanetTile candidate = start;
                    neighbors.Clear();
                    grid.GetTileNeighbors(start, neighbors);
                    foreach (PlanetTile neighbor in neighbors)
                    {
                        float score = Vector3.Dot(direction, centers[neighbor.tileId]);
                        if (score <= best) continue;
                        best = score;
                        candidate = neighbor;
                    }
                    if (candidate == start) return start;
                    start = candidate;
                }
            }
        }
    }

    [HarmonyPatch(typeof(WorldGenStep_Lakes), nameof(WorldGenStep_Lakes.GenerateFresh))]
    internal static class VanillaLakes
    {
        private static bool Prefix(PlanetLayer layer) => !(EarthMod.State?.Enabled == true && layer == Find.WorldGrid.Surface);
    }

    [HarmonyPatch(typeof(WorldGenStep_Roads), nameof(WorldGenStep_Roads.GenerateFresh))]
    internal static class VanillaRoads
    {
        private static bool Prefix(PlanetLayer layer) => !(EarthMod.State?.Enabled == true && layer == Find.WorldGrid.Surface);
    }

    [HarmonyPatch(typeof(WorldGenStep_AncientRoads), nameof(WorldGenStep_AncientRoads.GenerateFresh))]
    internal static class VanillaAncientRoads
    {
        private static bool Prefix(PlanetLayer layer) => !(EarthMod.State?.Enabled == true && layer == Find.WorldGrid.Surface);
    }

    public sealed class AtlasNamesStep : WorldGenStep
    {
        public override int SeedPart => 196218441;

        public override void GenerateFresh(string seed, PlanetLayer layer)
        {
            WorldGrid grid = Find.WorldGrid;
            if (EarthMod.State?.Enabled != true || layer != grid.Surface) return;
            string[] rows = File.ReadAllLines(Path.Combine(EarthMod.Root, "Data", "places.tsv"));
            var tiles = grid.Tiles.Select(t =>
            {
                Vector3 position = grid.GetTileCenter(t.tile);
                string kind = t.PrimaryBiome.defName switch
                {
                    "Lake" => "lake",
                    "Ocean" => "sea",
                    _ => "land"
                };
                return (Tile: t, Position: position, Direction: position.normalized, Kind: kind);
            }).ToArray();
            var used = new HashSet<(string, int)>();
            var defs = new Dictionary<string, FeatureDef>
            {
                ["sea"] = DefDatabase<FeatureDef>.GetNamed("Ocean"),
                ["lake"] = DefDatabase<FeatureDef>.GetNamed("Lake"),
                ["land"] = DefDatabase<FeatureDef>.GetNamed("TemperateForest")
            };
            var features = Find.WorldFeatures;
            features.features.RemoveAll(feature => feature.layer == layer);
            foreach (var candidate in tiles) candidate.Tile.feature = null;
            foreach (string row in rows)
            {
                string[] parts = row.Split('\t');
                var point = new GeoPoint(double.Parse(parts[1], CultureInfo.InvariantCulture),
                    double.Parse(parts[2], CultureInfo.InvariantCulture));
                Vector3 direction = WorldGeography.Direction(point);
                float bestScore = 0.9992f;
                Tile best = null;
                Vector3 anchor = default;
                foreach (var candidate in tiles)
                {
                    if (candidate.Kind != parts[0]) continue;
                    float score = Vector3.Dot(candidate.Direction, direction);
                    if (score <= bestScore || used.Contains((parts[0], candidate.Tile.tile.tileId))) continue;
                    best = candidate.Tile;
                    anchor = candidate.Position;
                    bestScore = score;
                }
                if (best == null || !used.Add((parts[0], best.tile.tileId))) continue;
                var label = new WorldFeature(defs[parts[0]], layer)
                {
                    name = parts[4],
                    drawCenter = anchor,
                    maxDrawSizeInTiles = float.Parse(parts[3], CultureInfo.InvariantCulture)
                };
                features.features.Add(label);
                best.feature ??= label;
            }
            AtlasLabelDensity.Prune(features, layer);
            features.textsCreated = false;
        }
    }

    [HarmonyPatch(typeof(WorldFeatures), nameof(WorldFeatures.UpdateFeatures))]
    internal static class AtlasLabelDensity
    {
        private static readonly float LandSeparation = (float)Math.Cos(360d / 6371d);
        private static readonly float LakeSeparation = (float)Math.Cos(400d / 6371d);
        private static readonly HashSet<string> GreatLakes = new(StringComparer.Ordinal)
        {
            "Lake Erie", "Lake Huron", "Lake Michigan", "Lake Ontario", "Lake Superior"
        };

        private static void Prefix(WorldFeatures __instance)
        {
            if (!__instance.textsCreated && EarthMod.State?.Enabled == true)
                Prune(__instance, Find.WorldGrid.Surface);
        }

        internal static void Prune(WorldFeatures world, PlanetLayer surface)
        {
            var removed = new HashSet<WorldFeature>();
            var land = new List<Vector3>();
            var lakes = new List<Vector3>();
            foreach (WorldFeature feature in world.features.Where(feature => feature.layer == surface)
                .OrderByDescending(feature => GreatLakes.Contains(feature.name))
                .ThenByDescending(feature => feature.maxDrawSizeInTiles))
            {
                string kind = feature.def.defName;
                if (kind is not ("TemperateForest" or "Lake")) continue;
                bool isLake = kind == "Lake";
                var nearby = isLake ? lakes : land;
                float threshold = isLake ? LakeSeparation : LandSeparation;
                Vector3 direction = feature.drawCenter.normalized;
                if (!GreatLakes.Contains(feature.name) && nearby.Any(point => Vector3.Dot(point, direction) > threshold))
                    removed.Add(feature);
                else
                    nearby.Add(direction);
            }
            if (removed.Count == 0) return;
            world.features.RemoveAll(removed.Contains);
            foreach (Tile tile in Find.WorldGrid.Tiles)
                if (tile.feature != null && removed.Contains(tile.feature))
                    tile.feature = null;
        }
    }

    internal static class ColonyImport
    {
        internal sealed class Import
        {
            public GeoPoint Center;
            public Feature[] Features;
            public byte[] Cover;
            public bool[] Water;
            public bool[] Development;
            public bool[] Protected;
            public bool HasMappedHydrography;
            public Layout InteriorLayout;
            public Layout SurfaceLayout;
            public readonly Dictionary<Feature, BuildingFinish> BuildingFinishes = new();
            public bool FactionBase;
        }

        internal static readonly ConditionalWeakTable<Map, Import> Imports = new();
        private static Pack[] hydrography;

        private static IEnumerable<Pack> WaterPacks()
        {
            if (hydrography != null) return hydrography;
            string directory = Path.Combine(EarthMod.Root, "Data", "Hydro");
            var packs = new List<Pack>();
            if (Directory.Exists(directory))
                foreach (string child in Directory.EnumerateDirectories(directory).OrderBy(path => path, StringComparer.Ordinal))
                {
                    try { packs.Add(new Pack(child)); }
                    catch (Exception error) when (EarthMod.DataError(error))
                    { Log.Warning("[Earth GIS] Hydrography supplement unavailable: " + error.Message); }
                }
            return hydrography = packs.ToArray();
        }

        private static byte[] CoverAt(Map map, GeoPoint center)
        {
            try
            {
                using var source = new LandCover(Path.Combine(EarthMod.Root, "Data", "land-cover.zip"));
                if (!source.HasArchive) return null;
                int width = map.Size.x, height = map.Size.z;
                var layout = new Layout(width, height, center, (_, _) => true);
                var classes = new byte[width * height];
                bool any = false;
                for (int z = 0; z < height; z++)
                for (int x = 0; x < width; x++)
                {
                    byte value = source.Sample(layout.Location(x, z));
                    classes[z * width + x] = value;
                    any |= value != 0;
                }
                return any ? classes : null;
            }
            catch (Exception error) when (EarthMod.DataError(error))
            {
                Log.Warning("[Earth GIS] Local land-cover data unavailable: " + error.Message);
                return null;
            }
        }

        internal static bool Prepare(Map map)
        {
            EarthWorld state = EarthMod.State;
            if (state?.Enabled != true || state.MappingVersion != 1 || !map.Tile.Valid || map.IsPocketMap ||
                !Find.WorldGrid[map.Tile].OnSurface) return false;
            bool factionBase = map.ParentFaction != null && map.ParentFaction != Faction.OfPlayer &&
                state.TrySettlementPin(map.Parent as Settlement, out _);
            if (!factionBase && (map.ParentFaction != Faction.OfPlayer ||
                    (!(map.Parent is Settlement) && Find.GameInitData?.startingTile != map.Tile))) return false;
            state.RefreshPacks();
            GeoPoint center = factionBase && state.TrySettlementPin(map.Parent as Settlement, out var site)
                ? site : state.MapCenter(map.Tile);
            double latRadius = map.Size.z / (2 * Layout.MetresPerDegree);
            double lonRadius = map.Size.x / (2 * Layout.EastScale(center.Lat));
            try
            {
                bool osmCoverage = false, hydroCoverage = false;
                bool CoversWindow(Pack pack) => pack.CoversWindow(center, lonRadius, latRadius);
                Feature[] Read(double x, double y)
                {
                    var result = Pack.ReadOverlaps(state.Packs, center, x, y,
                        (pack, error) => Log.Warning($"[Earth GIS] Local geometry from {pack.Id} unavailable: {error.Message}"),
                        out var readable);
                    osmCoverage = readable.Any(CoversWindow);
                    return result;
                }
                Feature[] WaterAt()
                {
                    hydroCoverage = false;
                    var water = new List<Feature>();
                    foreach (Pack pack in WaterPacks())
                    {
                        if (!pack.Intersects(center, lonRadius, latRadius)) continue;
                        try
                        {
                            water.AddRange(pack.Query(center, lonRadius, latRadius).ToArray());
                            hydroCoverage |= CoversWindow(pack);
                        }
                        catch (Exception error) when (EarthMod.DataError(error))
                        { Log.Warning("[Earth GIS] Local hydrography unavailable: " + error.Message); }
                    }
                    return water.DistinctBy(f => (f.Kind, f.Id)).ToArray();
                }
                Feature[] features;
                try { features = Read(lonRadius, latRadius); }
                catch (Exception error) when (EarthMod.DataError(error))
                {
                    Log.Warning("[Earth GIS] Local OSM geometry unavailable: " + error.Message);
                    if (factionBase) return false;
                    features = Array.Empty<Feature>();
                }
                var water = WaterAt();
                var cover = state.RealBiome ? CoverAt(map, center) : null;
                bool Near(GeoPoint p) => Math.Abs(GeoPoint.Wrap(p.Lon - center.Lon)) <= lonRadius &&
                    Math.Abs(p.Lat - center.Lat) <= latRadius;
                if (!factionBase && !state.HasPin(map.Tile) && cover == null && water.Length == 0 && features.Length > 0 &&
                    !features.Any(f => f.Kind is 1 or 2 or 3 or 4 or 9 or 10 or 11 or 12 or 13 or 14 or 15 && f.Paths[0].Any(Near)))
                {
                    double searchLat = 3000 / Layout.MetresPerDegree;
                    double searchLon = 3000 / Layout.EastScale(center.Lat);
                    GeoPoint? nearby = Read(searchLon, searchLat)
                        .Where(f => f.Kind is 1 or 3 or 4 or 9 or 10 or 11 or 12 or 13 or 14 or 15)
                        .SelectMany(f => f.Paths[0].Take(f.Kind == 1 ? 1 : int.MaxValue))
                        .Where(p => Math.Abs(p.Lat - center.Lat) <= searchLat &&
                            Math.Abs(GeoPoint.Wrap(p.Lon - center.Lon)) <= searchLon)
                        .OrderByDescending(p => WorldGeography.Score(p, center)).Distinct()
                        .Where(p => WorldGeography.Contains(map.Tile, p) && state.Packs.Any(pack => pack.Covers(p)))
                        .Select(p => (GeoPoint?)p).FirstOrDefault();
                    if (nearby.HasValue)
                    {
                        center = nearby.Value;
                        features = Read(lonRadius, latRadius);
                        water = WaterAt();
                        cover = state.RealBiome ? CoverAt(map, center) : null;
                        state.SetPin(map.Tile, center);
                    }
                }
                bool hasRelief = false;
                if (features.Length == 0 && water.Length == 0 && cover == null)
                {
                    try
                    {
                        hasRelief = float.IsFinite(new Elevation(Path.Combine(EarthMod.Root, "Data", "Elevation"))
                            .Sample(center));
                    }
                    catch (Exception error) when (EarthMod.DataError(error))
                    { Log.Warning("[Earth GIS] Local elevation unavailable: " + error.Message); }
                }
                if (features.Length == 0 && water.Length == 0 && cover == null && !hasRelief)
                {
                    Log.Message($"[Earth GIS] Vanilla fallback at {center.Lat:F5}, {center.Lon:F5}: no local GIS layers cover this window.");
                    return false;
                }
                var geometry = features.Concat(water).ToArray();
                if (factionBase)
                {
                    var preview = new Layout(map.Size.x, map.Size.z, center, (_, _) => true);
                    preview.Draw(geometry, ensureExit: false);
                    preview.EnsureExit(canStart: (x, z) => HasAdjacentDoor(preview, x, z));
                    if (!preview.Start.HasValue)
                    {
                        Log.Message($"[Earth GIS] Using vanilla faction base at {map.Parent.Label}: no reachable GIS building.");
                        return false;
                    }
                }
                Imports.Add(map, new Import
                {
                    Center = center,
                    Features = geometry,
                    Cover = cover,
                    HasMappedHydrography = osmCoverage || hydroCoverage,
                    FactionBase = factionBase
                });
                return true;
            }
            catch (Exception error) when (EarthMod.DataError(error))
            {
                Log.Warning("[Earth GIS] Local map fell back to vanilla: " + error.Message);
                return false;
            }
        }

        private static bool HasAdjacentDoor(Layout layout, int x, int z) =>
            (layout[x, z] is 0 or 5 or 6 || Layout.IsSidewalk(layout[x, z]) || Layout.IsPavedRoad(layout[x, z])) &&
            (layout[x - 1, z] == 8 || layout[x + 1, z] == 8 || layout[x, z - 1] == 8 || layout[x, z + 1] == 8);
    }

    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateContentsIntoMap))]
    internal static class ColonyGeneration
    {
        private static readonly HashSet<string> ReplacedSteps = new(StringComparer.Ordinal)
        {
            "Roads", "ScatterRuinsSimple", "ScatterShrines", "ScatterRoadDebris", "ScatterCaveDebris",
            "AncientUtilityBuilding", "AncientTurret", "AncientFences", "AncientMechs", "MechanoidRemains",
            "AncientPollutionJunk", "AncientExostriderRemains", "AncientRuins_Scarlands",
            "AncientRuins_Special", "FrozenRuins"
        };

        private static void Prefix(ref IEnumerable<GenStepWithParams> genStepDefs, Map map)
        {
            if (!ColonyImport.Prepare(map)) return;
            bool factionBase = ColonyImport.Imports.TryGetValue(map, out var import) && import.FactionBase;
            genStepDefs = genStepDefs.Where(step => !ReplacedSteps.Contains(step.def.defName) &&
                (!factionBase || step.def.defName is not ("Settlement" or "SettlementPower")) &&
                step.def.genStep is not GenStep_ScatterRuinsSimple);
        }
    }

    public sealed class ElevationStep : GenStep
    {
        public override int SeedPart => 196218439;

        public override void Generate(Map map, GenStepParams parms)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import)) return;
            int width = map.Size.x, height = map.Size.z;
            var layout = new Layout(width, height, import.Center, (_, _) => true, trackFootprints: true);
            layout.Draw(import.Features, ensureExit: false);
            MapGenerator.SetVar(AvoidGeysersOnDevelopedGround.ExclusionsKey, layout.Footprints);
            var surface = new Elevation(Path.Combine(EarthMod.Root, "Data", "Elevation"));
            var samples = new float[width * height];
            Array.Fill(samples, float.NaN);
            float lowest = float.PositiveInfinity;
            int sampled = 0;
            try
            {
                for (int z = 0; z < height; z++)
                for (int x = 0; x < width; x++)
                {
                    float metres = surface.Sample(layout.Location(x, z));
                    samples[z * width + x] = metres;
                    if (!float.IsFinite(metres)) continue;
                    lowest = Math.Min(lowest, metres);
                    sampled++;
                }
            }
            catch (Exception error) when (EarthMod.DataError(error))
            {
                sampled = 0;
                Log.Warning("[Earth GIS] Local elevation unavailable: " + error.Message);
            }

            var elevation = MapGenerator.Elevation;
            var caves = MapGenerator.Caves;
            import.Protected = new bool[width * height];
            import.Water = new bool[width * height];
            import.Development = new bool[width * height];
            for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                var cell = new IntVec3(x, 0, z);
                int index = z * width + x;
                import.Water[index] = layout[x, z] == 2;
                import.Development[index] = layout.IsDeveloped(x, z);
                // Ancient concrete lacks the Road tag used by vanilla's geyser validator.
                layout.Footprints[index] |= Layout.IsPavedRoad(layout[x, z]);
                if (sampled > 0 && float.IsFinite(samples[z * width + x]))
                {
                    elevation[cell] = TerrainGridValue(samples, width, height, x, z, lowest);
                    caves[cell] = 0;
                }

                if (!HasDevelopmentNearby(layout, x, z, width, height)) continue;
                import.Protected[index] = true;
                elevation[cell] = Math.Min(elevation[cell], 0.55f);
                caves[cell] = 0;
            }
            LocalTerrain.ApplyMappedWater(map, import.Water);
            Log.Message($"[Earth GIS] Applied elevation samples to {sampled}/{samples.Length} cells.");
        }

        private static bool HasDevelopmentNearby(Layout layout, int x, int z, int width, int height)
        {
            for (int row = Math.Max(0, z - 2); row <= Math.Min(height - 1, z + 2); row++)
            for (int col = Math.Max(0, x - 2); col <= Math.Min(width - 1, x + 2); col++)
                if (layout.IsDeveloped(col, row)) return true;
            return false;
        }

        private static float TerrainGridValue(float[] samples, int width, int height, int x, int z, float lowest)
        {
            const int radius = 12;
            int left = Math.Max(0, x - radius), right = Math.Min(width - 1, x + radius);
            int bottom = Math.Max(0, z - radius), top = Math.Min(height - 1, z + radius);
            float dx = Grade(samples[z * width + left], samples[z * width + right], right - left);
            float dz = Grade(samples[bottom * width + x], samples[top * width + x], top - bottom);
            float slope = MathF.Sqrt(dx * dx + dz * dz);
            float relief = Math.Max(0, samples[z * width + x] - lowest);
            // Vanilla RockFromGrid starts placing natural stone at 0.70.
            return 0.42f + Math.Min(relief * 0.006f, 0.34f) + Math.Min(slope * 0.18f, 0.25f);
        }

        private static float Grade(float a, float b, int distance) =>
            distance == 0 || !float.IsFinite(a) || !float.IsFinite(b) ? 0 : (b - a) / distance;
    }

    [HarmonyPatch]
    internal static class ProceduralCoast
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(TileMutatorWorker_Coast),
                nameof(TileMutatorWorker_Coast.GeneratePostElevationFertility));
            yield return AccessTools.DeclaredMethod(typeof(TileMutatorWorker_Coast),
                nameof(TileMutatorWorker_Coast.GeneratePostTerrain));
        }

        private static bool Prefix(Map map) =>
            !ColonyImport.Imports.TryGetValue(map, out var import) || !import.HasMappedHydrography;
    }

    [HarmonyPatch(typeof(GenStep_Terrain), nameof(GenStep_Terrain.Generate))]
    internal static class LocalTerrain
    {
        private static void Postfix(Map map)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import) || import.Water == null) return;
            var soil = TerrainDefOf.Soil;
            var gravel = DefDatabase<TerrainDef>.GetNamed("Gravel");
            var shallow = DefDatabase<TerrainDef>.GetNamed("WaterShallow");
            int defaulted = 0, removedWater = 0, mappedWater = 0;
            using (map.pathing.DisableIncrementalScope())
            foreach (IntVec3 cell in map.AllCells)
            {
                int index = cell.z * map.Size.x + cell.x;
                var terrain = cell.GetTerrain(map);
                if (import.Water[index])
                {
                    if (terrain != shallow) map.terrainGrid.SetTerrain(cell, shallow);
                    mappedWater++;
                }
                else if (import.HasMappedHydrography && terrain.IsWater)
                {
                    map.terrainGrid.SetTerrain(cell, soil);
                    removedWater++;
                }
                else if (terrain == gravel && import.Cover?[index] is 10 or 20 or 30 or 40 or 50 or 90 or 95 &&
                    MapGenerator.Elevation[cell] < 0.70f)
                {
                    map.terrainGrid.SetTerrain(cell, soil);
                    defaulted++;
                }
            }
            Log.Message($"[Earth GIS] Local terrain: {mappedWater} mapped water cells, {removedWater} procedural water cells replaced, {defaulted} gravel cells returned to soil.");
        }

        internal static void ApplyMappedWater(Map map, bool[] water)
        {
            var shallow = DefDatabase<TerrainDef>.GetNamed("WaterShallow");
            using (map.pathing.DisableIncrementalScope())
                foreach (IntVec3 cell in map.AllCells)
                    if (water[cell.z * map.Size.x + cell.x]) map.terrainGrid.SetTerrain(cell, shallow);
        }
    }

    [HarmonyPatch(typeof(GenStep_RocksFromGrid), nameof(GenStep_RocksFromGrid.Generate))]
    internal static class ClearBuildingSites
    {
        private static void Postfix(Map map)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import) || import.Protected == null) return;
            foreach (IntVec3 cell in map.AllCells)
            {
                if (!import.Protected[cell.z * map.Size.x + cell.x]) continue;
                if (cell.GetEdifice(map) is Mineable rock) rock.Destroy(DestroyMode.Vanish);
                if (map.roofGrid.RoofAt(cell)?.isNatural == true) map.roofGrid.SetRoof(cell, null);
            }
        }
    }

    [HarmonyPatch(typeof(GenStep_ScatterThings), "IsRotationValid")]
    internal static class AvoidGeysersOnDevelopedGround
    {
        internal const string ExclusionsKey = "EarthGIS.GeyserExclusions";

        private static void Postfix(GenStep_ScatterThings __instance, IntVec3 loc, Rot4 rot, Map map, ref bool __result)
        {
            if (!__result || __instance is not GenStep_ScatterGeysers ||
                !MapGenerator.TryGetVar<bool[]>(ExclusionsKey, out var exclusions)) return;
            foreach (var cell in GenAdj.OccupiedRect(loc, rot, ThingDefOf.SteamGeyser.size))
            {
                if (!exclusions[cell.z * map.Size.x + cell.x]) continue;
                __result = false;
                return;
            }
        }
    }

    public sealed class ColonyStep : GenStep
    {
        public override int SeedPart => 196218440;

        public override void Generate(Map map, GenStepParams parms)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import)) return;
            bool interiors = EarthMod.State.Interiors;
            var layout = new Layout(map.Size.x, map.Size.z, import.Center, (x, z) =>
                new IntVec3(x, 0, z).Walkable(map), trackBuildings: true);
            layout.Draw(import.Features, ensureExit: false);
            import.SurfaceLayout = layout;
            if (interiors) import.InteriorLayout = layout;
            int cells = 0, sidewalks = 0, roads = 0, parking = 0;
            var concrete = DefDatabase<TerrainDef>.GetNamed("Concrete");
            var paved = DefDatabase<TerrainDef>.GetNamed("PavedTile");
            var ancientConcrete = DefDatabase<TerrainDef>.GetNamed("AncientConcrete");
            var water = DefDatabase<TerrainDef>.GetNamed("WaterShallow");
            var pole = DefDatabase<ThingDef>.GetNamed("EarthGIS_UtilityPole");
            var elevation = MapGenerator.Elevation;
            for (int z = 0; z < map.Size.z; z++)
            for (int x = 0; x < map.Size.x; x++)
            {
                byte kind = layout[x, z];
                var cell = new IntVec3(x, 0, z);
                int index = z * map.Size.x + x;
                // The later loose-stone step only grows formations on values at or below 0.55.
                if (import.Protected?[index] == true) elevation[cell] = 0.60f;
                if (kind == 0) continue;
                cells++;
                if (Layout.IsSidewalk(kind)) sidewalks++;
                if (kind == 11) parking++;
                bool pavedRoad = Layout.IsPavedRoad(kind);
                if (pavedRoad && kind != 11) roads++;
                var owner = layout.Owner(x, z);
                BuildingFinish finish = null;
                if (owner != null && !import.BuildingFinishes.TryGetValue(owner, out finish))
                    import.BuildingFinishes.Add(owner, finish = new BuildingFinish(owner, layout));
                map.terrainGrid.SetTerrain(cell, pavedRoad ? ancientConcrete : kind switch
                {
                    2 => water, 5 => paved, 1 or 7 or 8 => finish?.Floor ?? concrete, _ => concrete
                });
                ThingDef structure = kind == 7 ? ThingDefOf.Wall : kind == 8 ? ThingDefOf.Door : kind == 6 ? pole : null;
                if (structure == null || cell.GetEdifice(map) != null) continue;
                Thing thing = ThingMaker.MakeThing(structure, structure.MadeFromStuff
                    ? kind == 7 ? finish?.WallStuff ?? ThingDefOf.WoodLog : ThingDefOf.WoodLog : null);
                if (kind == 8 && map.ParentFaction != null) thing.SetFactionDirect(map.ParentFaction);
                GenSpawn.Spawn(thing, cell, map);
            }
            if (cells > 0) EarthMod.State.ImportedMaps.Add(map.uniqueID);
            Log.Message($"[Earth GIS] Applied {cells} GIS cells at {import.Center.Lat:F5}, {import.Center.Lon:F5}.");
            Log.Message($"[Earth GIS] Local streets: {sidewalks} concrete sidewalk cells, {roads} ancient concrete road cells, {parking} ancient concrete parking cells.");
            var preferred = MapGenerator.PlayerStartSpotValid ? MapGenerator.PlayerStartSpot : IntVec3.Invalid;
            layout.EnsureExit((x, z) =>
            {
                var cell = new IntVec3(x, 0, z);
                return cell.Walkable(map) && !cell.GetTerrain(map).IsWater;
            }, (x, z) =>
            {
                var cell = new IntVec3(x, 0, z);
                return (!interiors || layout.Owner(x, z) == null) && !cell.Roofed(map) &&
                    cell.GetAffordances(map).Contains(TerrainAffordanceDefOf.Heavy);
            }, preferred.IsValid ? (preferred.x, preferred.z) : null);
            if (layout.Start is { } start)
                MapGenerator.PlayerStartSpot = new IntVec3(start.X, 0, start.Y);
        }

    }

    public sealed class FactionGarrisonStep : GenStep
    {
        public override int SeedPart => 196218442;

        public override void Generate(Map map, GenStepParams parms)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import) || !import.FactionBase) return;
            var faction = map.ParentFaction;
            var traverse = TraverseParms.For(TraverseMode.PassDoors);
            IntVec3 center = MapGenerator.PlayerStartSpotValid ? MapGenerator.PlayerStartSpot : map.Center;
            var anchor = map.AllCells.OrderBy(cell => cell.DistanceToSquared(center))
                .FirstOrDefault(cell => cell.Standable(map) && !cell.GetTerrain(map).IsWater &&
                    map.reachability.CanReachMapEdge(cell, traverse), IntVec3.Invalid);
            if (!anchor.IsValid) return;
            var rect = CellRect.CenteredOn(anchor, 18).ClipInsideMap(map);
            var resolve = new ResolveParams
            {
                rect = rect,
                faction = faction,
                pawnGroupKindDef = PawnGroupKindDefOf.Settlement,
                singlePawnLord = LordMaker.MakeNewLord(faction, new LordJob_DefendBase(faction, anchor, 25000), map),
                singlePawnSpawnCellExtraPredicate = cell => !cell.GetTerrain(map).IsWater &&
                    map.reachability.CanReachMapEdge(cell, traverse),
                thingSetMakerDef = ThingSetMakerDefOf.MapGen_DefaultStockpile,
                lootMarketValue = 1800f,
                sitePart = parms.sitePart
            };
            var group = resolve;
            group.pawnGroupMakerParams = new PawnGroupMakerParms
            {
                tile = map.Tile,
                faction = faction,
                groupKind = PawnGroupKindDefOf.Settlement,
                points = SymbolResolver_Settlement.DefaultPawnsPoints.RandomInRange,
                inhabitants = true,
                seed = Rand.Int
            };
            BaseGen.globalSettings.map = map;
            BaseGen.symbolStack.Push("lootScatter", resolve);
            BaseGen.symbolStack.Push("pawnGroup", group);
            BaseGen.Generate();
            Log.Message($"[Earth GIS] Generated a GIS faction base for {faction.Name} at {map.Parent.Label}.");
        }
    }

    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateMap))]
    internal static class FinishPavement
    {
        private static void Postfix(Map __result)
        {
            if (__result == null || !ColonyImport.Imports.TryGetValue(__result, out var import)) return;
            ColonyImport.Imports.Remove(__result);
            if (import.SurfaceLayout == null) return;
            var asphalt = DefDatabase<TerrainDef>.GetNamed("BrokenAsphalt");
            var concrete = DefDatabase<TerrainDef>.GetNamed("AncientConcrete");
            using (__result.pathing.DisableIncrementalScope())
                foreach (var cell in __result.AllCells)
                    if (Layout.IsPavedRoad(import.SurfaceLayout[cell.x, cell.z]) && cell.GetTerrain(__result) == asphalt)
                        __result.terrainGrid.SetTerrain(cell, concrete);
        }
    }

    [HarmonyPatch(typeof(GenStep_Plants), nameof(GenStep_Plants.Generate))]
    internal static class MappedVegetation
    {
        private static void Prefix(Map map, out HashSet<Plant> __state)
        {
            __state = ColonyImport.Imports.TryGetValue(map, out var import) && import.Cover != null ?
                map.listerThings.AllThings.OfType<Plant>().ToHashSet() : null;
        }

        private static void Postfix(Map map, HashSet<Plant> __state)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import)) return;
            if (__state == null) return;
            foreach (Plant plant in map.listerThings.AllThings.OfType<Plant>().ToArray())
            {
                if (__state.Contains(plant)) continue;
                IntVec3 cell = plant.Position;
                int index = cell.z * map.Size.x + cell.x;
                bool tree = plant.def.plant.IsTree;
                float keep = import.Cover[index] switch
                {
                    20 => tree ? 0.08f : 0.70f,
                    30 => tree ? 0.02f : 0.75f,
                    40 => 0f,
                    50 or 60 => 0.04f,
                    90 or 95 => tree ? 0.15f : 0.85f,
                    100 => tree ? 0f : 0.45f,
                    _ => 1f
                };
                if (import.Development?[index] == true || !Rand.Chance(keep))
                    plant.Destroy(DestroyMode.Vanish);
            }
        }
    }

    public sealed class Credits : MapComponent
    {
        public Credits(Map map) : base(map) { }

        public override void MapComponentOnGUI()
        {
            if (Find.CurrentMap != map || EarthMod.State?.ImportedMaps.Contains(map.uniqueID) != true) return;
            Widgets.Label(new UnityEngine.Rect(UI.screenWidth / 2f - 145, 4, 290, 24),
                "© OpenStreetMap contributors (ODbL)");
        }
    }
}

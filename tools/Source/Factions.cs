using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EarthGIS
{
    [HarmonyPatch(typeof(WorldGenStep_Factions), nameof(WorldGenStep_Factions.GenerateFresh))]
    internal static class EarthFactionGeneration
    {
        private const string PrefixId = "EarthGIS_";
        private const string SpaceX = "SpaceX";
        private const string SpaceFaction = "TradersGuild";
        internal static FactionDef CreatingFaction;
        private const string Antarctica = "Antarctica";
        private const int CorporateSitesPerContinent = 11;
        private sealed record Site(string Faction, int Id, string Name, GeoPoint Center, byte Region, string Continent)
        {
            internal Vector3 Direction { get; } = WorldGeography.Direction(Center);
        }

        private readonly record struct SiteTile(PlanetTile Tile, Vector3 Direction, byte Region, bool Antarctic);

        private static bool Prefix(PlanetLayer layer)
        {
            int roster = EarthMod.GeneratingRoster;
            if (roster == 0) return true;
            if (!layer.IsRootSurface)
            {
                if (roster != 2 || !layer.Def.isSpace ||
                    !Find.FactionManager.AllFactionsListForReading.Any(IsOrbitalSpaceX)) return true;
                // Keep the original definition and instance for Odyssey's stations, incidents and trade.
                var configuredOrbit = Find.World.info.factions ?? DefaultFactions();
                FactionGenerator.GenerateFactionsIntoWorldLayer(layer,
                    configuredOrbit.Where(def => def.defName != SpaceFaction).ToList());
                return false;
            }
            Site[] sites;
            byte[] regions;
            try
            {
                string data = Path.Combine(EarthMod.Root, "Data");
                sites = File.ReadLines(Path.Combine(data, "faction-sites.tsv")).Where(line => line.Length != 0)
                    .Select(line => line.Split('\t')).Where(parts => parts[0] == roster.ToString(CultureInfo.InvariantCulture))
                    .Select(ReadSite).OrderBy(site => site.Faction, StringComparer.Ordinal).ThenBy(site => site.Id).ToArray();
                if (sites.Length == 0 || sites.Select(site => (site.Faction, site.Id)).Distinct().Count() != sites.Length)
                    throw new InvalidDataException("Empty or duplicate faction sites.");
                regions = new byte[1440 * 720];
                using var raster = new GZipStream(File.OpenRead(Path.Combine(data, "faction-regions.gz")), CompressionMode.Decompress);
                raster.ReadExactly(regions);
                if (raster.ReadByte() != -1) throw new InvalidDataException("Invalid region raster size.");
            }
            catch (Exception error) when (EarthMod.DataError(error))
            {
                Log.Warning("[Earth GIS] Earth roster unavailable. Using vanilla factions. " + error.Message);
                return true;
            }
            var defs = sites.Select(site => site.Faction).Distinct()
                .ToDictionary(id => id, id => DefDatabase<FactionDef>.GetNamedSilentFail(PrefixId + id));
            if (roster == 2 && ModsConfig.OdysseyActive &&
                DefDatabase<FactionDef>.GetNamedSilentFail(SpaceFaction) is { } orbitalDef)
                defs[SpaceX] = orbitalDef;
            if (defs.Values.Any(def => def == null))
            {
                Log.Warning("[Earth GIS] Missing Earth faction definitions. Using vanilla factions.");
                return true;
            }

            var defaults = DefaultFactions();
            var configured = Find.World.info.factions ?? defaults;
            var vanilla = configured.Where(def => def.isPlayer || def.hidden).ToList();
            foreach (var hidden in defaults.Where(def => def.hidden))
                if (!vanilla.Contains(hidden)) vanilla.Add(hidden);
            if (!vanilla.Any(def => def.isPlayer))
                vanilla.AddRange(defaults.Where(def => def.isPlayer));
            FactionGenerator.GenerateFactionsIntoWorldLayer(layer, vanilla);
            var factions = new Dictionary<string, Faction>(StringComparer.Ordinal);
            foreach (var entry in defs)
            {
                try
                {
                    CreatingFaction = entry.Value;
                    FactionGenerator.CreateFactionAndAddToManager(layer, entry.Value);
                }
                finally { CreatingFaction = null; }
                var faction = Find.FactionManager.AllFactionsListForReading.Single(f => f.def == entry.Value);
                if (entry.Key == SpaceX) faction.Name = SpaceX;
                factions.Add(entry.Key, faction);
            }
            Find.IdeoManager.SortIdeos();
            var state = EarthMod.State;
            state.Roster = roster;
            var candidates = Find.WorldGrid.Tiles.Where(tile => tile.OnSurface && !tile.WaterCovered &&
                    tile.PrimaryBiome.canBuildBase && tile.PrimaryBiome.implemented && tile.hilliness != Hilliness.Impassable)
                .Select(tile =>
                {
                    GeoPoint location = EarthMod.Center(tile.tile);
                    return new SiteTile(tile.tile, WorldGeography.Direction(location), RegionAt(regions, location),
                        location.Lat <= -60);
                }).ToArray();
            var byRegion = candidates.Where(tile => !tile.Antarctic).ToLookup(tile => tile.Region);
            var companyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var occupiedSites = new List<Site>();
            var random = new System.Random(GenText.StableStringHash(Find.World.info.seedString + "|OurWorld.Sites|" + roster));

            bool Place(Site site)
            {
                IEnumerable<SiteTile> near = roster == 1 ? byRegion[site.Region] : candidates;
                bool antarctic = site.Continent == Antarctica;
                var best = FindSiteTile(site, near, antarctic);
                if (!best.Valid) return false;

                var settlement = (Settlement)WorldObjectMaker.MakeWorldObject(layer.Def.SettlementWorldObjectDef);
                settlement.Tile = best;
                settlement.SetFaction(factions[site.Faction]);
                settlement.Name = site.Name;
                Find.WorldObjects.Add(settlement);
                state.SetSettlementPin(settlement, site.Center);
                occupiedSites.Add(site);
                companyCounts[site.Faction] = companyCounts.GetValueOrDefault(site.Faction) + 1;
                return true;
            }

            void Fill(IEnumerable<Site> pool, int count)
            {
                var ranked = pool.Select(site => (Site: site, Variation: 0.68 + random.NextDouble() * 0.64)).ToList();
                double minimumDistance = 2 - 2 * Math.Cos((roster == 1 ? 35d : 70d) / 6371d);
                int placed = 0;
                while (ranked.Count > 0 && placed < count)
                {
                    int best = -1;
                    double bestScore = -1;
                    for (int i = 0; i < ranked.Count; i++)
                    {
                        var entry = ranked[i];
                        double separation = 4;
                        foreach (var other in occupiedSites)
                            separation = Math.Min(separation, (entry.Site.Direction - other.Direction).sqrMagnitude);
                        if (separation < minimumDistance) continue;
                        double diversity = roster == 1 ? 1 : 1 + 0.35 * companyCounts.GetValueOrDefault(entry.Site.Faction);
                        double score = Math.Sqrt(separation) * entry.Variation / diversity;
                        if (score <= bestScore) continue;
                        bestScore = score;
                        best = i;
                    }
                    if (best < 0) break;
                    Site site = ranked[best].Site;
                    ranked.RemoveAt(best);
                    if (Place(site)) placed++;
                }
            }

            if (roster == 1)
            {
                foreach (var group in sites.GroupBy(site => site.Region).OrderBy(_ => random.Next()))
                {
                    int area = byRegion[group.Key].Count();
                    int quota = Math.Clamp((int)Math.Round(6 + 0.24 * Math.Sqrt(area)), 6, 20);
                    Fill(group, quota);
                }
            }
            else
            {
                // Keep the orbital faction represented on land without reserving any particular launch site.
                Fill(sites.Where(site => site.Faction == SpaceX && site.Continent != Antarctica), 1);
                foreach (var group in sites.Where(site => site.Continent != Antarctica)
                    .GroupBy(site => site.Continent).OrderBy(_ => random.Next()))
                {
                    int alreadyPlaced = occupiedSites.Count(site => site.Continent == group.Key);
                    Fill(group, CorporateSitesPerContinent - alreadyPlaced);
                }
                Fill(sites.Where(site => site.Continent == Antarctica), random.Next(1, 3));
            }

            string totals = roster == 2 ? string.Join(", ", occupiedSites.GroupBy(site => site.Continent)
                .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Key}: {group.Count()}")) : "";
            Log.Message($"[Earth GIS] Sampled {occupiedSites.Count} settlements from {sites.Length} candidate sites. {totals}");
            return false;
        }

        private static PlanetTile FindSiteTile(Site site, IEnumerable<SiteTile> tiles, bool antarctic)
        {
            // Coastal sites can need a nearby land tile, but political candidates are restricted to their own bloc.
            double minimumScore = Math.Cos((antarctic ? 150d : 110d) / 6371d);
            return tiles.Where(tile => tile.Antarctic == antarctic)
                .Select(tile => (tile.Tile, Distance: Vector3.Dot(site.Direction, tile.Direction)))
                .Where(tile => tile.Distance >= minimumScore).OrderByDescending(tile => tile.Distance)
                .ThenBy(tile => tile.Tile.tileId).Select(tile => tile.Tile).FirstOrDefault(tile =>
                    !Find.WorldObjects.AnyWorldObjectAt(tile) && TileFinder.IsValidTileForNewSettlement(tile),
                    PlanetTile.Invalid);
        }

        internal static void ApplyRelations(World world, string seed)
        {
            var factions = world.factionManager.AllFactionsListForReading;
            var player = factions.FirstOrDefault(faction => faction.IsPlayer);
            if (player == null) return;
            bool corporate = world.GetComponent<EarthWorld>().Roster == 2;
            var list = factions.Where(faction => faction.def.defName.StartsWith(PrefixId, StringComparison.Ordinal) ||
                    (corporate && IsOrbitalSpaceX(faction)))
                .OrderBy(faction => IsOrbitalSpaceX(faction) ? PrefixId + SpaceX : faction.def.defName,
                    StringComparer.Ordinal).ToList();
            for (int i = 0; i < list.Count; i++)
            for (int j = i + 1; j < list.Count; j++)
                SetRelations(list[i], list[j], FactionRelationKind.Neutral, 0);
            var random = new System.Random(GenText.StableStringHash(seed + "|EarthGIS.Factions"));
            for (int i = list.Count - 1; i > 0; i--)
            {
                int index = random.Next(i + 1);
                (list[i], list[index]) = (list[index], list[i]);
            }
            for (int i = 0; i < list.Count; i++)
                SetRelations(list[i], player, i < 2 ? FactionRelationKind.Ally :
                    i < 5 ? FactionRelationKind.Hostile : FactionRelationKind.Neutral, i < 2 ? 80 : i < 5 ? -80 : 0);
        }

        internal static bool IsOrbitalSpaceX(Faction faction) =>
            faction != null && faction.def.defName == SpaceFaction && faction.Name == SpaceX;

        private static List<FactionDef> DefaultFactions() =>
            DefDatabase<FactionDef>.AllDefs.Where(def => def.requiredCountAtGameStart > 0 &&
                !DefDatabase<FactionDef>.AllDefs.Any(other => other.requiredCountAtGameStart > 0 && other.replacesFaction == def))
                .SelectMany(def => Enumerable.Repeat(def, def.requiredCountAtGameStart)).ToList();

        private static void SetRelations(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            a.SetRelation(new FactionRelation(b, kind) { baseGoodwill = goodwill });
            b.SetRelation(new FactionRelation(a, kind) { baseGoodwill = goodwill });
        }

        private static byte RegionAt(byte[] regions, GeoPoint point)
        {
            int x = Math.Clamp((int)((point.Lon + 180) * 4), 0, 1439);
            int y = Math.Clamp((int)((point.Lat + 90) * 4), 0, 719);
            return regions[y * 1440 + x];
        }

        private static Site ReadSite(string[] parts)
        {
            if (parts.Length != 10) throw new InvalidDataException("Invalid faction site record.");
            double x = double.Parse(parts[4], CultureInfo.InvariantCulture), y = double.Parse(parts[5], CultureInfo.InvariantCulture);
            if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 180 || Math.Abs(y) > 90 || parts[3].Length == 0)
                throw new InvalidDataException("Invalid faction site coordinates.");
            return new Site(parts[1], int.Parse(parts[2], CultureInfo.InvariantCulture), parts[3], new GeoPoint(x, y),
                byte.Parse(parts[6], CultureInfo.InvariantCulture), parts[9]);
        }
    }

    [HarmonyPatch(typeof(FactionGenerator), nameof(FactionGenerator.NewGeneratedFaction),
        typeof(PlanetLayer), typeof(FactionGeneratorParms))]
    internal static class SuppressRandomEarthHome
    {
        private static void Prefix(ref FactionGeneratorParms parms, out bool __state)
        {
            __state = EarthFactionGeneration.CreatingFaction != null &&
                parms.factionDef == EarthFactionGeneration.CreatingFaction;
            if (__state) parms.hidden = true;
        }

        private static void Postfix(Faction __result, bool __state)
        {
            if (__state && __result != null) __result.hidden = false;
        }
    }

    [HarmonyPatch(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.TraderKind), MethodType.Getter)]
    internal static class SurfaceSpaceXTrade
    {
        private static void Postfix(Settlement ___settlement, ref TraderKindDef __result)
        {
            if (__result != null || EarthMod.State?.Roster != 2 || !___settlement.Tile.Valid ||
                !___settlement.Tile.Tile.OnSurface || !EarthFactionGeneration.IsOrbitalSpaceX(___settlement.Faction)) return;
            var traders = DefDatabase<FactionDef>.GetNamedSilentFail("EarthGIS_SpaceX")?.baseTraderKinds;
            if (traders?.Count > 0)
                __result = traders[(int)(unchecked((uint)___settlement.HashOffset()) % (uint)traders.Count)];
        }
    }

    [HarmonyPatch(typeof(Settlement), nameof(Settlement.GetFloatMenuOptions))]
    internal static class EarthSettlementVisitMenu
    {
        private static IEnumerable<FloatMenuOption> Postfix(IEnumerable<FloatMenuOption> options,
            Settlement __instance, Caravan caravan)
        {
            foreach (var option in options) yield return option;
            if (!EarthSettlementVisit.CanVisit(__instance)) yield break;
            foreach (var option in CaravanArrivalActionUtility.GetFloatMenuOptions(
                () => EarthSettlementVisit.CanVisit(__instance), () => new EarthSettlementVisit(__instance),
                "Enter settlement map", caravan, __instance.Tile, __instance))
                yield return option;
        }
    }

    public sealed class EarthSettlementVisit : CaravanArrivalAction
    {
        private Settlement settlement;
        public EarthSettlementVisit() { }
        public EarthSettlementVisit(Settlement settlement) => this.settlement = settlement;
        public override string Label => "Enter settlement map: " + settlement.Label;
        public override string ReportString => "Visiting " + settlement.Label;

        internal static bool CanVisit(Settlement site) => site is { Spawned: true, Visitable: true } &&
            EarthMod.State?.TrySettlementPin(site, out _) == true;

        public override FloatMenuAcceptanceReport StillValid(Caravan caravan, PlanetTile destinationTile) =>
            CanVisit(settlement);

        public override void Arrived(Caravan caravan)
        {
            if (!CanVisit(settlement)) return;
            if (settlement.HasMap) Enter(caravan);
            else LongEventHandler.QueueLongEvent(() => Enter(caravan), "GeneratingMapForNewEncounter", false, null);
        }

        private void Enter(Caravan caravan)
        {
            if (!CanVisit(settlement)) return;
            var map = GetOrGenerateMapUtility.GetOrGenerateMap(settlement.Tile, null);
            CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Edge,
                CaravanDropInventoryMode.DoNotDrop, draftColonists: false);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref settlement, "settlement");
        }
    }
}


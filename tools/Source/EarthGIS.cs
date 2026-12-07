using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EarthGIS
{
    public sealed class EarthMod : Mod
    {
        internal static EarthMod Instance { get; private set; }
        internal static string Root;
        internal static bool Requested;
        internal static bool Generating;
        internal static bool RequestedRealBiome;
        internal static bool GeneratingRealBiome;
        internal static bool RequestedInteriors = true;
        internal static bool GeneratingInteriors;
        internal static int RequestedRoster = 1;
        internal static int GeneratingRoster;
        internal static EarthWorld State => Find.World?.GetComponent<EarthWorld>();

        private readonly PackImportOptions importOptions = new();

        internal static EarthGISSettings Settings;

        public override string SettingsCategory() => "OurWorld";
        public override void DoSettingsWindowContents(Rect inRect) => importOptions.Draw(inRect);

        public EarthMod(ModContentPack content) : base(content)
        {
            Instance = this;
            Root = content.RootDir;
            Settings = GetSettings<EarthGISSettings>();
            new Harmony("ourworld.gis").PatchAll(typeof(EarthMod).Assembly);
        }

        internal static List<Pack> Discover()
        {
            var packs = new List<Pack>();
            var directories = new[] { Root, PackImport.DataDirectory, PackImport.FallbackDirectory };
            var children = directories.Where(path => path != null).Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(PackFolders);
            foreach (string child in children.OrderBy(p => p, StringComparer.Ordinal))
            {
                try { packs.Add(new Pack(child)); }
                catch (Exception error) when (DataError(error))
                {
                    Log.Warning("[Earth GIS] Ignoring pack " + Path.GetFileName(child) + ": " + error.Message);
                }
            }
            return packs.OrderByDescending(p => p.Snapshot, StringComparer.Ordinal)
                .ThenBy(p => p.Id, StringComparer.Ordinal).ThenByDescending(p => p.Schema)
                .ThenBy(p => p.Fingerprint, StringComparer.Ordinal).ToList();
        }

        private static string[] PackFolders(string root)
        {
            string path = Path.Combine(root, "Packs");
            try { return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>(); }
            catch (Exception error) when (DataError(error))
            {
                Log.Warning("[OurWorld] Cannot read map storage at " + path + ": " + error.Message);
                return Array.Empty<string>();
            }
        }

        internal static bool DataError(Exception error) =>
            error is IOException || error is InvalidDataException ||
            error is UnauthorizedAccessException || error is FormatException ||
            error is ArgumentException || error is OverflowException;

        internal static GeoPoint Center(PlanetTile tile)
        {
            Vector2 coords = Find.WorldGrid.LongLatOf(tile);
            return new GeoPoint(GeoPoint.Wrap(coords.x), coords.y);
        }
    }

    public sealed class EarthWorld : WorldComponent
    {
        internal bool Enabled;
        internal bool RealBiome;
        internal bool Interiors;
        internal int Roster;
        internal int MappingVersion = 1;
        internal List<string> Fingerprints = new();
        internal HashSet<int> ImportedMaps = new();
        private Dictionary<int, string> pins = new();
        private List<int> pinKeys;
        private List<string> pinValues;
        private Dictionary<int, string> settlementPins = new();
        private List<int> settlementKeys;
        private List<string> settlementValues;
        private List<Pack> packs;
        internal IReadOnlyList<Pack> Packs => packs ??= LoadBoundPacks();

        internal bool ShowCoverage;

        internal void RefreshPacks()
        {
            var refreshed = LoadBoundPacks();
            bool changed = packs == null || !packs.Select(p => p.Fingerprint).SequenceEqual(refreshed.Select(p => p.Fingerprint));
            packs = refreshed;
            if (changed) Find.World.renderer.SetDirty<CoverageLayer>(Find.WorldGrid.Surface);
        }

        internal int CoverageAt(GeoPoint point)
        {
            int coverage = 0;
            foreach (Pack pack in Packs)
            {
                if (!pack.Covers(point)) continue;
                if (pack.HasLocalChunk(point)) return 2;
                coverage = 1;
            }
            return coverage;
        }

        private List<Pack> LoadBoundPacks()
        {
            var result = new List<Pack>();
            foreach (Pack pack in EarthMod.Discover())
            {
                string fingerprint = pack.Id + "|" + pack.Fingerprint;
                if (!Fingerprints.Any(id => id.StartsWith(pack.Id + "|", StringComparison.Ordinal)))
                    Fingerprints.Add(fingerprint);
                if (Fingerprints.Contains(fingerprint)) result.Add(pack);
            }
            return result;
        }

        public EarthWorld(World world) : base(world) { }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref Enabled, "earthMode");
            Scribe_Values.Look(ref RealBiome, "earthRealBiome", false);
            Scribe_Values.Look(ref Interiors, "earthBuildingInteriors", false);
            Scribe_Values.Look(ref Roster, "earthFactionRoster", 0);
            Scribe_Values.Look(ref MappingVersion, "mappingVersion", 1);
            Scribe_Collections.Look(ref Fingerprints, "packFingerprints", LookMode.Value);
            Scribe_Collections.Look(ref ImportedMaps, "importedMaps", LookMode.Value);
            Scribe_Collections.Look(ref pins, "centers", LookMode.Value, LookMode.Value, ref pinKeys, ref pinValues);
            Scribe_Collections.Look(ref settlementPins, "earthFactionSites", LookMode.Value, LookMode.Value,
                ref settlementKeys, ref settlementValues);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                Fingerprints ??= new List<string>();
                ImportedMaps ??= new HashSet<int>();
                pins ??= new Dictionary<int, string>();
                settlementPins ??= new Dictionary<int, string>();
            }
        }

        internal void Bind(List<Pack> discovered)
        {
            packs = discovered.DistinctBy(p => p.Id).ToList();
            Fingerprints = packs.Select(p => p.Id + "|" + p.Fingerprint).ToList();
        }

        internal GeoPoint MapCenter(PlanetTile tile)
        {
            if (!pins.TryGetValue(tile.tileId, out string pin)) return EarthMod.Center(tile);
            string[] coords = pin.Split(',');
            return new GeoPoint(double.Parse(coords[0], CultureInfo.InvariantCulture),
                double.Parse(coords[1], CultureInfo.InvariantCulture));
        }

        internal void SetPin(PlanetTile tile, GeoPoint center) =>
            pins[tile.tileId] = FormattableString.Invariant($"{center.Lon:R},{center.Lat:R}");

        internal bool HasPin(PlanetTile tile) => pins.ContainsKey(tile.tileId);

        internal void ClearPin(PlanetTile tile) => pins.Remove(tile.tileId);

        internal void SetSettlementPin(Settlement settlement, GeoPoint center) =>
            settlementPins[settlement.ID] = FormattableString.Invariant($"{center.Lon:R},{center.Lat:R}");

        internal bool TrySettlementPin(Settlement settlement, out GeoPoint center)
        {
            center = default;
            if (Roster == 0 || settlement == null || !settlementPins.TryGetValue(settlement.ID, out string pin)) return false;
            string[] coords = pin.Split(',');
            center = new GeoPoint(double.Parse(coords[0], CultureInfo.InvariantCulture),
                double.Parse(coords[1], CultureInfo.InvariantCulture));
            return true;
        }
    }

    [HarmonyPatch(typeof(Page_CreateWorldParams), nameof(Page_CreateWorldParams.PreOpen))]
    internal static class ResetMode
    {
        private static void Postfix()
        {
            EarthMod.Requested = false;
            EarthMod.RequestedRealBiome = false;
            EarthMod.RequestedInteriors = true;
            EarthMod.RequestedRoster = 1;
        }
    }

    [HarmonyPatch(typeof(Page_CreateWorldParams), nameof(Page_CreateWorldParams.DoWindowContents))]
    internal static class WorldParams
    {
        private static void Postfix(Rect rect)
        {
            Widgets.CheckboxLabeled(new Rect(rect.x + 5, rect.yMax - 82, 215, 28), "Generate Earth (100% coverage)",
                ref EarthMod.Requested);
            if (EarthMod.Requested)
            {
                Widgets.CheckboxLabeled(new Rect(rect.x + 230, rect.yMax - 82, 185, 28), "Real-world biome",
                    ref EarthMod.RequestedRealBiome);
                Widgets.CheckboxLabeled(new Rect(rect.x + 5, rect.yMax - 110, 240, 28), "Generate building interiors",
                    ref EarthMod.RequestedInteriors);
                string roster = EarthMod.RequestedRoster == 2 ? "Multinational corporations" : "World powers and regional blocs";
                if (Widgets.ButtonText(new Rect(rect.x + 5, rect.yMax - 141, 340, 28), "Earth factions: " + roster))
                    Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption>
                    {
                        new("World powers and regional blocs", () => EarthMod.RequestedRoster = 1),
                        new("Multinational corporations", () => EarthMod.RequestedRoster = 2)
                    }));
            }
        }
    }

    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GenerateWorld))]
    internal static class GenerateEarth
    {
        private static void Prefix(ref float __0)
        {
            EarthMod.Generating = EarthMod.Requested;
            EarthMod.GeneratingRealBiome = EarthMod.Requested && EarthMod.RequestedRealBiome;
            EarthMod.GeneratingInteriors = EarthMod.Requested && EarthMod.RequestedInteriors;
            EarthMod.GeneratingRoster = EarthMod.Requested ? EarthMod.RequestedRoster : 0;
            EarthMod.Requested = false;
            EarthMod.RequestedRealBiome = false;
            EarthMod.RequestedInteriors = true;
            EarthMod.RequestedRoster = 1;
            if (EarthMod.Generating) __0 = 1f;
        }

        private static Exception Finalizer(Exception __exception)
        {
            EarthMod.Generating = false;
            EarthMod.GeneratingRealBiome = false;
            EarthMod.GeneratingInteriors = false;
            EarthMod.GeneratingRoster = 0;
            return __exception;
        }

        private static void Postfix(World __result, string seedString)
        {
            if (EarthMod.GeneratingRoster != 0 && __result?.GetComponent<EarthWorld>() is { Roster: > 0 })
                EarthFactionGeneration.ApplyRelations(__result, seedString);
        }
    }

    [HarmonyPatch(typeof(Page_SelectStartingSite), nameof(Page_SelectStartingSite.ExtraOnGUI))]
    internal static class SitePicker
    {
        private static void Postfix()
        {
            EarthWorld state = EarthMod.State;
            if (state?.Enabled != true) return;
            PlanetTile tile = Find.WorldInterface.SelectedTile;
            bool hasTile = tile.Valid && Find.WorldGrid[tile].OnSurface;
            var box = new Rect(12, 48, 364, 140);
            Widgets.DrawWindowBackground(box);
            GeoPoint center = hasTile ? state.MapCenter(tile) : new GeoPoint(0, 0);
            string coverage = state.Packs.Any(p => p.Covers(center)) ? "OSM pack covers this point" :
                state.Packs.Count == 0 ? "No matching OSM pack installed" : "Outside installed OSM coverage";
            Widgets.Label(new Rect(box.x + 10, box.y + 7, 340, 28), hasTile
                ? FormattableString.Invariant($"{center.Lat:F5}, {center.Lon:F5}  |  {coverage}")
                : "Select a world tile or enter coordinates.");
            Widgets.Label(new Rect(box.x + 10, box.y + 34, 340, 26), "© OpenStreetMap contributors (ODbL)");
            if (Widgets.ButtonText(new Rect(box.x + 10, box.y + 61, 167, 31), "Set map coordinates"))
                Find.WindowStack.Add(new PinDialog(state, center));
            if (hasTile && Widgets.ButtonText(new Rect(box.x + 186, box.y + 61, 150, 31), "Use tile center"))
                state.ClearPin(tile);
            if (Widgets.ButtonText(new Rect(box.x + 10, box.y + 99, 167, 31), "Download GIS areas"))
                Find.WindowStack.Add(new Dialog_ModSettings(EarthMod.Instance));
            CoverageControls.Draw(new Rect(box.x + 186, box.y + 99, 150, 31), state);
        }
    }

    internal sealed class PinDialog : Window
    {
        private readonly EarthWorld state;
        private string latitude;
        private string longitude;
        private string error;
        public override Vector2 InitialSize => new Vector2(440, 245);

        public PinDialog(EarthWorld state, GeoPoint center)
        {
            this.state = state;
            latitude = center.Lat.ToString("F6", CultureInfo.InvariantCulture);
            longitude = center.Lon.ToString("F6", CultureInfo.InvariantCulture);
            forcePause = true;
            absorbInputAroundWindow = true;
            doCloseX = true;
        }

        public override void DoWindowContents(Rect rect)
        {
            Widgets.Label(new Rect(0, 0, 130, 30), "Latitude");
            Widgets.Label(new Rect(0, 40, 130, 30), "Longitude");
            latitude = Widgets.TextField(new Rect(135, 0, 230, 30), latitude);
            longitude = Widgets.TextField(new Rect(135, 40, 230, 30), longitude);
            Widgets.Label(new Rect(0, 84, rect.width, 54), error ?? "Enter decimal degrees to select the tile and center its local map on that point.");
            if (!Widgets.ButtonText(new Rect(0, 146, 130, 32), "Set pin")) return;
            if (!double.TryParse(latitude, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) ||
                !double.TryParse(longitude, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) ||
                !double.IsFinite(lat) || !double.IsFinite(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180)
            {
                error = "Enter a valid latitude and longitude.";
                return;
            }
            var point = new GeoPoint(GeoPoint.Wrap(lon), lat);
            PlanetTile tile = Find.WorldInterface.SelectedTile;
            if (!tile.Valid || !Find.WorldGrid[tile].OnSurface || !WorldGeography.Contains(tile, point))
                tile = WorldGeography.Nearest(point);
            if (!tile.Valid || Find.WorldGrid[tile].WaterCovered)
            {
                error = "Those coordinates are on a water tile. Choose a site on land.";
                return;
            }
            state.SetPin(tile, point);
            Find.WorldInterface.SelectedTile = tile;
            Find.WorldCameraDriver.JumpTo(Find.WorldGrid.GetTileCenter(tile));
            Close();
        }
    }
}

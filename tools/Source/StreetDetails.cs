using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace EarthGIS
{
    public sealed class StreetDetailStep : GenStep
    {
        private const int ServiceLimit = 24;
        private const int WalkLimit = 12;
        private const int LampSpacing = 28;
        public override int SeedPart => 196218443;

        public override void Generate(Map map, GenStepParams parms)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import) || import.SurfaceLayout == null) return;
            var layout = import.SurfaceLayout;
            var concrete = DefDatabase<TerrainDef>.GetNamed("Concrete");
            var conduit = DefDatabase<ThingDef>.GetNamed("PowerConduit");
            var hidden = DefDatabase<ThingDef>.GetNamed("HiddenConduit");
            var lamp = DefDatabase<ThingDef>.GetNamed("FloodLight");
            var hydrant = DefDatabase<ThingDef>.GetNamed("EarthGIS_FireHydrant");
            var powerSwitch = DefDatabase<ThingDef>.GetNamed("PowerSwitch");
            var reserved = new HashSet<IntVec3>();
            var walls = new HashSet<IntVec3>();
            var shells = new Dictionary<Feature, List<IntVec3>>();
            var doors = new List<IntVec3>();
            var phase = Rand.Int;

            byte Kind(IntVec3 cell) => layout[cell.x, cell.z];
            bool Dry(IntVec3 cell) => cell.InBounds(map) && !cell.GetTerrain(map).IsWater;
            bool Channel(IntVec3 cell) => Dry(cell) && Kind(cell) is not (1 or 2 or 7 or 8) &&
                cell.Walkable(map) && cell.GetAffordances(map).Contains(TerrainAffordanceDefOf.Light);
            bool Yard(IntVec3 cell) => Channel(cell) && layout.Owner(cell.x, cell.z) == null &&
                cell.Standable(map) && cell.GetEdifice(map) == null && !Layout.IsPavedRoad(Kind(cell));
            bool IsVerge(IntVec3 cell) => Yard(cell) && Around(cell).Any(next => next.InBounds(map) && Kind(next) is 3 or 4);
            bool CanPlace(IntVec3 cell) => Yard(cell) && !Layout.IsSidewalk(Kind(cell)) &&
                !cell.Roofed(map) && !reserved.Contains(cell) &&
                (!MapGenerator.PlayerStartSpotValid || cell.DistanceToSquared(MapGenerator.PlayerStartSpot) > 4);
            bool InStreet(IntVec3 cell) => Channel(cell) && (Kind(cell) is 3 or 4 || Layout.IsSidewalk(Kind(cell)));

            foreach (var cell in map.AllCells)
            {
                if (Kind(cell) == 8 && cell.GetEdifice(map) is Building_Door) doors.Add(cell);
                if (Kind(cell) != 7 || cell.GetEdifice(map)?.def != ThingDefOf.Wall || !Dry(cell)) continue;
                walls.Add(cell);
                var owner = layout.Owner(cell.x, cell.z);
                if (owner == null) continue;
                if (!shells.TryGetValue(owner, out var shell)) shells.Add(owner, shell = new List<IntVec3>());
                shell.Add(cell);
            }

            int walks = 0;
            foreach (var door in doors)
            {
                var approaches = Around(door).Where(Yard).ToArray();
                reserved.UnionWith(approaches);
                var route = Search(approaches, Yard, cell => Layout.IsSidewalk(Kind(cell)), WalkLimit) ??
                    Search(approaches, Yard, IsVerge, WalkLimit);
                if (route == null) continue;
                foreach (var cell in route)
                {
                    reserved.Add(cell);
                    if (!Layout.IsSidewalk(Kind(cell))) map.terrainGrid.SetTerrain(cell, concrete);
                }
                walks++;
            }

            var mains = new HashSet<IntVec3>();
            var crossings = new Dictionary<IntVec3, int>();
            var lampAnchors = new List<IntVec3>();
            foreach (var feature in import.Features.Where(f => f.Kind is 3 or 4).OrderBy(f => f.Id))
            {
                var roadCells = new HashSet<IntVec3>();
                int nextLamp = (int)((uint)Gen.HashCombineInt(phase, unchecked((int)feature.Id)) % LampSpacing);
                foreach (var path in feature.Paths)
                {
                    IntVec3 previous = IntVec3.Invalid;
                    for (int i = 1; i < path.Length; i++)
                        foreach (var cell in Trace(layout, path[i - 1], path[i], map.Size))
                        {
                            if (!InStreet(cell)) { previous = IntVec3.Invalid; continue; }
                            if (previous.IsValid && previous.x != cell.x && previous.z != cell.z &&
                                Math.Abs(previous.x - cell.x) == 1 && Math.Abs(previous.z - cell.z) == 1)
                            {
                                var corner = new IntVec3(previous.x, 0, cell.z);
                                if (!InStreet(corner)) corner = new IntVec3(cell.x, 0, previous.z);
                                if (InStreet(corner)) roadCells.Add(corner);
                            }
                            previous = cell;
                            if (roadCells.Add(cell) && --nextLamp <= 0)
                            {
                                lampAnchors.Add(cell);
                                nextLamp = LampSpacing;
                            }
                        }
                }
                foreach (var cell in roadCells)
                {
                    mains.Add(cell);
                    crossings[cell] = crossings.GetValueOrDefault(cell) + 1;
                }
            }

            var lamps = new List<IntVec3>();
            var hydrants = new List<IntVec3>();
            foreach (var point in import.Features.Where(f => f.Kind is 13 or 14).OrderBy(f => f.Id))
            {
                var (x, y) = layout.Project(point.Paths[0][0]);
                var anchor = new IntVec3((int)Math.Floor(x), 0, (int)Math.Floor(y));
                if (!anchor.InBounds(map)) continue;
                PlaceFixture(anchor, 2, point.Kind == 13 ? lamps : hydrants);
            }
            int mappedLights = lamps.Count, mappedHydrants = hydrants.Count;
            foreach (var anchor in lampAnchors)
                if (walls.Any(wall => wall.DistanceToSquared(anchor) <= 18 * 18) &&
                    !lamps.Any(existing => existing.DistanceToSquared(anchor) < 21 * 21))
                    PlaceFixture(anchor, 7, lamps, 14);
            var corners = new List<IntVec3>();
            foreach (var corner in crossings.Where(item => item.Value > 1).Select(item => item.Key)
                         .OrderBy(cell => cell.x).ThenBy(cell => cell.z))
                if (!corners.Any(other => other.DistanceToSquared(corner) <= 4 * 4) &&
                    walls.Any(wall => wall.DistanceToSquared(corner) <= 18 * 18))
                    corners.Add(corner);
            if (corners.Count > 0)
                for (int i = (int)((uint)phase % Math.Min(3, corners.Count)); i < corners.Count; i += 3)
                    PlaceFixture(corners[i], 7, hydrants, 25);

            void PlaceFixture(IntVec3 anchor, int radius, List<IntVec3> collection, int separation = 0)
            {
                var cell = CellRect.CenteredOn(anchor, radius).ClipInsideMap(map).Cells
                    .Where(pos => pos.DistanceToSquared(anchor) <= radius * radius && CanPlace(pos) &&
                        !collection.Any(other => other.DistanceToSquared(pos) < separation * separation))
                    .OrderBy(pos => pos.DistanceToSquared(anchor)).ThenBy(pos => pos.x).ThenBy(pos => pos.z)
                    .FirstOrDefault(IntVec3.Invalid);
                if (!cell.IsValid) return;
                collection.Add(cell);
                reserved.Add(cell);
            }

            var routeMap = BuildStreetRoutes(mains, Channel);
            var hiddenCells = new HashSet<IntVec3>(mains);
            var services = new List<List<IntVec3>>();
            int connected = 0;
            foreach (var shell in shells.OrderBy(entry => entry.Key.Id).Select(entry => entry.Value))
            {
                var nearest = shell.SelectMany(Around).Where(routeMap.ContainsKey)
                    .OrderBy(cell => routeMap[cell].Distance).ThenBy(cell => cell.x).ThenBy(cell => cell.z)
                    .FirstOrDefault(IntVec3.Invalid);
                if (!nearest.IsValid) continue;
                var branch = Branch(nearest, routeMap);
                hiddenCells.UnionWith(branch);
                services.Add(branch);
                connected++;
            }
            foreach (var cell in lamps)
                if (routeMap.TryGetValue(cell, out var route) && route.Distance <= 8)
                    hiddenCells.UnionWith(Branch(cell, routeMap));

            var planned = new HashSet<IntVec3>(hiddenCells);
            planned.UnionWith(walls);
            var switches = new HashSet<IntVec3>();
            foreach (var branch in services.Where(branch => branch.Count >= 4))
            {
                if (switches.Count >= 8) break;
                foreach (var cell in branch)
                {
                    if (mains.Contains(cell) || !CanPlace(cell) ||
                        switches.Any(other => other.DistanceToSquared(cell) < 24 * 24) ||
                        !IsolatesService(cell, planned, mains)) continue;
                    switches.Add(cell);
                    break;
                }
            }

            int wallCount = 0, buriedCount = 0;
            using (map.pathing.DisableIncrementalScope())
            {
                foreach (var cell in walls.OrderBy(c => c.x).ThenBy(c => c.z))
                    if (SpawnTransmitter(map, conduit, cell)) wallCount++;
                foreach (var cell in hiddenCells.OrderBy(c => c.x).ThenBy(c => c.z))
                    if (SpawnTransmitter(map, switches.Contains(cell) ? powerSwitch : hidden, cell))
                        buriedCount++;
                foreach (var cell in lamps) Spawn(map, lamp, cell);
                foreach (var cell in hydrants) Spawn(map, hydrant, cell);
            }
            Log.Message($"[Earth GIS] Street details: {wallCount} wall conduits, {buriedCount} street and branch transmitters, " +
                $"{connected} building connections, {walks} front walks, {lamps.Count} lights ({mappedLights} mapped), " +
                $"{hydrants.Count} hydrants ({mappedHydrants} mapped), {switches.Count} branch switches.");
        }

        private static bool SpawnTransmitter(Map map, ThingDef def, IntVec3 cell)
        {
            if (cell.GetThingList(map).Any(thing => thing.TryGetComp<CompPowerTransmitter>() != null) ||
                GenSpawn.WouldWipeAnythingWith(cell, Rot4.North, def, map, thing => thing is not Plant && thing is not Filth))
                return false;
            Spawn(map, def, cell);
            return true;
        }

        private static void Spawn(Map map, ThingDef def, IntVec3 cell)
        {
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
            if (map.ParentFaction != null) thing.SetFactionDirect(map.ParentFaction);
            GenSpawn.Spawn(thing, cell, map);
        }

        private static IEnumerable<IntVec3> Around(IntVec3 cell)
        {
            foreach (var direction in GenAdj.CardinalDirections) yield return cell + direction;
        }

        private static IEnumerable<IntVec3> Trace(Layout layout, GeoPoint from, GeoPoint to, IntVec3 size)
        {
            var (x, z) = layout.Project(from);
            var (endX, endZ) = layout.Project(to);
            double dx = endX - x, dz = endZ - z;
            double low = 0, high = 1;
            bool Clip(double start, double delta, int extent)
            {
                if (Math.Abs(delta) < 1e-9) return start >= 0 && start < extent;
                double a = -start / delta, b = (extent - 1e-6 - start) / delta;
                low = Math.Max(low, Math.Min(a, b));
                high = Math.Min(high, Math.Max(a, b));
                return low <= high;
            }
            if (!Clip(x, dx, size.x) || !Clip(z, dz, size.z)) yield break;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dz)) * (high - low) * 2));
            for (int i = 0; i <= steps; i++)
            {
                double t = low + (high - low) * i / steps;
                yield return new IntVec3((int)Math.Floor(x + dx * t), 0, (int)Math.Floor(z + dz * t));
            }
        }

        private static List<IntVec3> Search(IEnumerable<IntVec3> origins, Func<IntVec3, bool> allowed,
            Func<IntVec3, bool> goal, int limit)
        {
            var links = origins.Distinct().ToDictionary(cell => cell, cell => (Parent: IntVec3.Invalid, Distance: 1));
            var queue = new Queue<IntVec3>(links.Keys);
            while (queue.TryDequeue(out var cell))
            {
                if (goal(cell)) return Branch(cell, links);
                int distance = links[cell].Distance;
                if (distance >= limit) continue;
                foreach (var next in Around(cell))
                    if (allowed(next) && links.TryAdd(next, (cell, distance + 1))) queue.Enqueue(next);
            }
            return null;
        }

        private static Dictionary<IntVec3, (IntVec3 Parent, int Distance)> BuildStreetRoutes(
            HashSet<IntVec3> mains, Func<IntVec3, bool> allowed)
        {
            var links = new Dictionary<IntVec3, (IntVec3 Parent, int Distance)>();
            var queue = new Queue<IntVec3>();
            foreach (var cell in mains.OrderBy(c => c.x).ThenBy(c => c.z))
            {
                links.Add(cell, (IntVec3.Invalid, 0));
                queue.Enqueue(cell);
            }
            while (queue.TryDequeue(out var cell))
            {
                int distance = links[cell].Distance;
                if (distance >= ServiceLimit) continue;
                foreach (var next in Around(cell))
                    if (allowed(next) && links.TryAdd(next, (cell, distance + 1))) queue.Enqueue(next);
            }
            return links;
        }

        private static List<IntVec3> Branch(IntVec3 from, Dictionary<IntVec3, (IntVec3 Parent, int Distance)> links)
        {
            var path = new List<IntVec3>();
            for (IntVec3 cell = from; cell.IsValid; cell = links[cell].Parent) path.Add(cell);
            return path;
        }

        private static bool IsolatesService(IntVec3 cell, HashSet<IntVec3> planned, HashSet<IntVec3> mains)
        {
            var sides = Around(cell).Where(planned.Contains).ToArray();
            if (sides.Length != 2) return false;
            bool HasMain(IntVec3 side)
            {
                var visited = new HashSet<IntVec3> { cell, side };
                var queue = new Queue<IntVec3>();
                queue.Enqueue(side);
                while (queue.TryDequeue(out var next))
                {
                    if (mains.Contains(next)) return true;
                    foreach (var neighbor in Around(next))
                        if (planned.Contains(neighbor) && visited.Add(neighbor)) queue.Enqueue(neighbor);
                }
                return false;
            }
            return HasMain(sides[0]) != HasMain(sides[1]);
        }
    }

    [HarmonyPatch(typeof(BackCompatibility), nameof(BackCompatibility.BackCompatibleDefName))]
    internal static class MigrateStreetLamps
    {
        private static void Postfix(Type defType, string defName, ref string __result)
        {
            if (defType == typeof(ThingDef) && defName == "EarthGIS_StreetLamp")
                __result = "FloodLight";
        }
    }
}

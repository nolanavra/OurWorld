using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using Verse;

namespace EarthGIS
{
    public sealed class InteriorStep : GenStep
    {
        private const int MinimumRoom = 9;
        private const int MaxRoofSpan = 6;
        private static readonly Rot4[] Rotations = { Rot4.North, Rot4.East, Rot4.South, Rot4.West };
        public override int SeedPart => 196218441;

        public override void Generate(Map map, GenStepParams parms)
        {
            if (!ColonyImport.Imports.TryGetValue(map, out var import) || import.InteriorLayout == null) return;
            var layout = import.InteriorLayout;
            import.InteriorLayout = null;
            var elapsed = Stopwatch.StartNew();
            int mapSeed = Rand.Int;
            var buildings = new Dictionary<Feature, List<IntVec3>>();
            foreach (IntVec3 cell in map.AllCells)
            {
                var owner = layout.Owner(cell.x, cell.z);
                if (owner == null) continue;
                if (!buildings.TryGetValue(owner, out var cells)) buildings.Add(owner, cells = new List<IntVec3>());
                cells.Add(cell);
            }
            int generated = 0, rooms = 0, furnishings = 0;
            var uses = new int[6];
            using (map.pathing.DisableIncrementalScope())
            foreach (var entry in buildings.OrderBy(entry => entry.Key.Id))
            {
                var random = new Random(Gen.HashCombineInt(mapSeed, unchecked((int)(entry.Key.Id ^ (entry.Key.Id >> 32)))));
                if (Build(map, layout, entry.Key, import.BuildingFinishes[entry.Key], entry.Value, random,
                    out int roomCount, out int furnitureCount))
                {
                    generated++;
                    rooms += roomCount;
                    furnishings += furnitureCount;
                    uses[entry.Key.Use]++;
                }
            }
            Log.Message($"[Earth GIS] Generated {generated} building interiors, {rooms} rooms and {furnishings} furnishings in {elapsed.ElapsedMilliseconds} ms. OSM use counts (unknown, residential, commercial, industrial, civic, accessory): {string.Join(", ", uses)}.");
        }

        private static bool Build(Map map, Layout layout, Feature building, BuildingFinish finish,
            List<IntVec3> cells, Random random,
            out int roomCount, out int furnitureCount)
        {
            roomCount = furnitureCount = 0;
            var floor = new HashSet<IntVec3>();
            var shell = new HashSet<IntVec3>();
            IntVec3 door = IntVec3.Invalid;
            foreach (var cell in cells)
            {
                if (cell.x <= 1 || cell.z <= 1 || cell.x >= map.Size.x - 2 || cell.z >= map.Size.z - 2) return false;
                var edifice = cell.GetEdifice(map);
                switch (layout[cell.x, cell.z])
                {
                    case 1 when edifice == null && cell.Standable(map) && !cell.GetTerrain(map).IsWater: floor.Add(cell); break;
                    case 7 when edifice?.def == ThingDefOf.Wall: shell.Add(cell); break;
                    case 8 when edifice is Building_Door && !door.IsValid: door = cell; break;
                    default: return false;
                }
            }
            if (floor.Count < MinimumRoom || !door.IsValid) return false;
            var entrance = Neighbors(door).FirstOrDefault(floor.Contains, IntVec3.Invalid);
            if (!entrance.IsValid || !Neighbors(door).Any(cell => cell != entrance && cell.Standable(map) &&
                    !cell.GetTerrain(map).IsWater && layout.Owner(cell.x, cell.z) == null)) return false;
            foreach (var cell in floor)
            foreach (var next in Neighbors(cell))
            {
                if (next == door || floor.Contains(next) || shell.Contains(next)) continue;
                if (!layout.SharesWall(next.x, next.z, building) || next.GetEdifice(map)?.def != ThingDefOf.Wall)
                    return false;
                shell.Add(next);
            }
            if (Connected(floor, entrance).Count != floor.Count) return false;

            byte use = finish.Use;
            int maxRooms = use == 5 ? 1 : use == 3 ? 2 : 4;
            var rooms = new List<HashSet<IntVec3>> { new(floor) };
            var partitions = new Dictionary<IntVec3, bool>();
            var axes = FootprintAxes(building);
            for (int i = 0; i < rooms.Count && rooms.Count < maxRooms; i++)
            {
                if (!TrySplit(rooms[i], entrance, partitions, axes, random, smallAnnex: use == 3,
                        out var first, out var second)) continue;
                rooms[i--] = first;
                rooms.Add(second);
            }
            foreach (var partition in partitions.OrderBy(entry => entry.Key.x).ThenBy(entry => entry.Key.z))
            {
                Spawn(partition.Value ? ThingDefOf.Door : ThingDefOf.Wall, partition.Key, Rot4.North, map,
                    partition.Value ? ThingDefOf.WoodLog : finish.WallStuff);
                if (!partition.Value) shell.Add(partition.Key);
                floor.Remove(partition.Key);
            }

            rooms = rooms.OrderByDescending(room => room.Contains(entrance)).ThenByDescending(room => room.Count).ToList();
            var walkable = new HashSet<IntVec3>(floor);
            var reserved = Neighbors(door).Where(floor.Contains).ToHashSet();
            foreach (var internalDoor in partitions.Where(entry => entry.Value).Select(entry => entry.Key))
            {
                walkable.Add(internalDoor);
                reserved.UnionWith(Neighbors(internalDoor).Where(floor.Contains));
            }
            var interactionCells = new HashSet<IntVec3>();
            for (int i = 0; i < rooms.Count; i++)
                foreach (string defName in Furniture(use, i, rooms.Count, random))
                    if (TryFurnish(map, rooms[i], entrance, walkable, reserved, interactionCells, defName, random))
                        furnitureCount++;

            var roof = DefDatabase<RoofDef>.GetNamed("RoofConstructed");
            foreach (var cell in shell.Concat(floor).Concat(partitions.Keys).Append(door).Distinct())
                if (!cell.Roofed(map) && HasRoofSupport(cell, shell))
                    map.roofGrid.SetRoof(cell, roof);
            roomCount = rooms.Count;
            return true;
        }

        private static IEnumerable<IntVec3> Neighbors(IntVec3 cell)
        {
            foreach (IntVec3 direction in GenAdj.CardinalDirections) yield return cell + direction;
        }

        private static HashSet<IntVec3> Connected(HashSet<IntVec3> cells, IntVec3 start)
        {
            var reached = new HashSet<IntVec3>();
            if (!cells.Contains(start)) return reached;
            reached.Add(start);
            var queue = new Queue<IntVec3>();
            queue.Enqueue(start);
            while (queue.TryDequeue(out var cell))
                foreach (var next in Neighbors(cell))
                    if (cells.Contains(next) && reached.Add(next)) queue.Enqueue(next);
            return reached;
        }

        private static (double X, double Z)[] FootprintAxes(Feature building)
        {
            var ring = building.Paths[0];
            double longest = 0, x = 1, z = 0;
            double scale = Layout.EastScale(ring[0].Lat);
            for (int i = 1; i < ring.Length; i++)
            {
                double dx = GeoPoint.Wrap(ring[i].Lon - ring[i - 1].Lon) * scale;
                double dz = (ring[i].Lat - ring[i - 1].Lat) * Layout.MetresPerDegree;
                double length = dx * dx + dz * dz;
                if (length <= longest) continue;
                longest = length;
                x = dx / Math.Sqrt(length);
                z = dz / Math.Sqrt(length);
            }
            return new[] { (x, z), (-z, x) };
        }

        private static bool TrySplit(HashSet<IntVec3> room, IntVec3 entrance, Dictionary<IntVec3, bool> partitions,
            (double X, double Z)[] axes, Random random, bool smallAnnex, out HashSet<IntVec3> first,
            out HashSet<IntVec3> second)
        {
            first = second = null;
            if (room.Count < 27) return false;
            var protectedCells = partitions.Where(entry => entry.Value)
                .SelectMany(entry => Neighbors(entry.Key)).ToHashSet();
            protectedCells.Add(entrance);
            var candidates = axes.SelectMany(axis =>
            {
                double Project(IntVec3 cell) => cell.x * axis.X + cell.z * axis.Z;
                int min = (int)Math.Ceiling(room.Min(Project));
                int max = (int)Math.Floor(room.Max(Project));
                return Enumerable.Range(min, Math.Max(0, max - min + 1))
                    .Select(offset => (Axis: axis, Offset: (double)offset));
            })
                .OrderBy(_ => random.Next()).Take(20);
            foreach (var line in candidates)
            {
                double Axis(IntVec3 cell) => cell.x * line.Axis.X + cell.z * line.Axis.Z - line.Offset;
                // Include cells touched by the line so diagonal partitions form a connected staircase.
                double halfWidth = 0.5 * (Math.Abs(line.Axis.X) + Math.Abs(line.Axis.Z));
                var cut = room.Where(cell => Math.Abs(Axis(cell)) <= halfWidth + 1e-7).ToHashSet();
                if (cut.Count < 3 || cut.Overlaps(protectedCells) || Connected(cut, cut.First()).Count != cut.Count)
                    continue;
                var left = room.Where(cell => Axis(cell) < -halfWidth - 1e-7).ToHashSet();
                var right = room.Where(cell => Axis(cell) > halfWidth + 1e-7).ToHashSet();
                if (left.Count < MinimumRoom || right.Count < MinimumRoom ||
                    (smallAnnex && Math.Min(left.Count, right.Count) > room.Count / 4) ||
                    Connected(left, left.First()).Count != left.Count || Connected(right, right.First()).Count != right.Count)
                    continue;
                foreach (var door in cut.OrderBy(cell => cell.x).ThenBy(cell => cell.z).OrderBy(_ => random.Next()))
                foreach (var step in GenAdj.CardinalDirections)
                {
                    if (step.x * line.Axis.X + step.z * line.Axis.Z <= 1e-7) continue;
                    var low = door - step;
                    var high = door + step;
                    bool openLow = cut.Contains(low) && Neighbors(low).Any(left.Contains) &&
                        !Neighbors(low).Any(right.Contains);
                    bool openHigh = cut.Contains(high) && Neighbors(high).Any(right.Contains) &&
                        !Neighbors(high).Any(left.Contains);
                    if ((!left.Contains(low) && !openLow) || (!right.Contains(high) && !openHigh)) continue;
                    // Clear a stair cell when the doorway needs one more cell for a straight approach.
                    if (openLow) { cut.Remove(low); left.Add(low); }
                    if (openHigh) { cut.Remove(high); right.Add(high); }
                    if (!Neighbors(door).Any(cut.Contains))
                    {
                        if (openLow) { cut.Add(low); left.Remove(low); }
                        if (openHigh) { cut.Add(high); right.Remove(high); }
                        continue;
                    }
                    foreach (var cell in cut) partitions.Add(cell, cell == door);
                    first = left;
                    second = right;
                    return true;
                }
            }
            return false;
        }

        private static IEnumerable<string> Furniture(byte use, int room, int count, Random random)
        {
            if (use == 1 && (room > 0 || count == 1)) yield return "Bed";
            if (use == 2 || use == 3 || use == 5) yield return "ShelfSmall";
            if (use == 3 && room == 0 && random.Next(2) == 0) yield return "HandTailoringBench";
            if ((use is 1 or 2 or 4) && room == 0)
            {
                yield return "Table1x2c";
                yield return random.Next(2) == 0 ? "Stool" : "DiningChair";
            }
        }

        private static bool TryFurnish(Map map, HashSet<IntVec3> room, IntVec3 entrance, HashSet<IntVec3> walkable,
            HashSet<IntVec3> reserved, HashSet<IntVec3> interactionCells, string defName, Random random)
        {
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null) return false;
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.WoodLog : null);
            var positions = room.OrderBy(cell => cell.x).ThenBy(cell => cell.z).OrderBy(_ => random.Next()).Take(32);
            int firstRotation = random.Next(Rotations.Length);
            foreach (var cell in positions)
            for (int i = 0; i < Rotations.Length; i++)
            {
                var rotation = Rotations[(i + firstRotation) % Rotations.Length];
                var occupied = GenAdj.OccupiedRect(cell, rotation, def.size).ToArray();
                if (occupied.Any(pos => !room.Contains(pos) || !walkable.Contains(pos) || reserved.Contains(pos) ||
                        interactionCells.Contains(pos) || pos.GetEdifice(map) != null)) continue;
                thing.Position = cell;
                thing.Rotation = rotation;
                IntVec3 interaction = def.hasInteractionCell ? thing.InteractionCell : IntVec3.Invalid;
                if (interaction.IsValid && (!room.Contains(interaction) || !walkable.Contains(interaction) ||
                        occupied.Contains(interaction))) continue;
                walkable.ExceptWith(occupied);
                bool connected = Connected(walkable, entrance).Count == walkable.Count;
                if (connected)
                {
                    GenSpawn.Spawn(thing, cell, map, rotation);
                    if (interaction.IsValid) interactionCells.Add(interaction);
                    return true;
                }
                walkable.UnionWith(occupied);
            }
            return false;
        }

        private static bool HasRoofSupport(IntVec3 cell, HashSet<IntVec3> walls)
        {
            for (int dx = -MaxRoofSpan; dx <= MaxRoofSpan; dx++)
            for (int dz = -MaxRoofSpan; dz <= MaxRoofSpan; dz++)
                if (dx * dx + dz * dz <= MaxRoofSpan * MaxRoofSpan &&
                    walls.Contains(cell + new IntVec3(dx, 0, dz))) return true;
            return false;
        }

        private static void Spawn(ThingDef def, IntVec3 cell, Rot4 rotation, Map map, ThingDef material)
        {
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? material : null);
            if (thing is Building_Door) thing.SetFactionDirect(map.ParentFaction);
            GenSpawn.Spawn(thing, cell, map, rotation);
        }
    }
}

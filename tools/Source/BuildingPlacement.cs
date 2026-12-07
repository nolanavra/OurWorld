using System;
using System.Collections.Generic;
using System.Linq;

namespace EarthGIS
{
    internal sealed partial class Layout
    {
        private sealed class BuildingShape
        {
            internal readonly Feature Feature;
            internal readonly (double X, double Y)[] Outline;
            internal readonly double Left, Right, Bottom, Top;
            internal readonly int Winding;
            internal readonly Dictionary<(int X, int Y), byte> Tiles = new();
            internal readonly HashSet<BuildingShape> Adjoining = new();
            internal (int X, int Y) Offset;

            internal BuildingShape(Feature feature, (double X, double Y)[] outline)
            {
                Feature = feature;
                Outline = outline;
                Left = outline.Min(p => p.X);
                Right = outline.Max(p => p.X);
                Bottom = outline.Min(p => p.Y);
                Top = outline.Max(p => p.Y);
                double twiceArea = 0;
                for (int i = 1; i < outline.Length; i++)
                    twiceArea += outline[i - 1].X * outline[i].Y - outline[i].X * outline[i - 1].Y;
                Winding = twiceArea >= 0 ? 1 : -1;
            }
        }

        private readonly Dictionary<int, HashSet<Feature>> sharedWalls = new();
        private static readonly (int X, int Y)[] BuildingOffsets =
        {
            (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1),
            (2, 0), (-2, 0), (0, 2), (0, -2), (1, 1), (-1, 1), (1, -1), (-1, -1)
        };

        internal bool SharesWall(int x, int y, Feature building) =>
            sharedWalls.TryGetValue(y * width + x, out var members) && members.Contains(building);

        private void MarkSharedWall(int index, BuildingShape a, BuildingShape b)
        {
            if (!sharedWalls.TryGetValue(index, out var members))
                sharedWalls.Add(index, members = new HashSet<Feature>());
            members.Add(a.Feature);
            members.Add(b.Feature);
        }

        private void PlaceBuildings(List<BuildingShape> buildings)
        {
            for (int i = 0; i < buildings.Count; i++)
            for (int j = i + 1; j < buildings.Count; j++)
            {
                var a = buildings[i];
                var b = buildings[j];
                if (!HasSharedEdge(a, b)) continue;
                a.Adjoining.Add(b);
                b.Adjoining.Add(a);
            }

            var claimed = new BuildingShape[cells.Length];
            var drawn = new BuildingShape[cells.Length];
            var visited = new HashSet<BuildingShape>();
            foreach (var first in buildings)
            {
                if (!visited.Add(first)) continue;
                var group = new List<BuildingShape> { first };
                for (int i = 0; i < group.Count; i++)
                    foreach (var adjacent in group[i].Adjoining.OrderBy(b => b.Feature.Id))
                        if (visited.Add(adjacent)) group.Add(adjacent);
                var offset = BuildingOffsets.FirstOrDefault(shift => Fits(group, shift, claimed, clearance: 1));
                if (offset == (0, 0) && !Fits(group, offset, claimed, clearance: 1))
                    offset = BuildingOffsets.FirstOrDefault(shift => Fits(group, shift, claimed, clearance: 0));
                foreach (var building in group.OrderBy(b => b.Feature.Id))
                {
                    building.Offset = offset;
                    foreach (var tile in building.Tiles)
                    {
                        int x = tile.Key.X + offset.X, y = tile.Key.Y + offset.Y;
                        int index = y * width + x;
                        claimed[index] = building;
                        if (Footprints != null) Footprints[index] = true;
                        if (!available[index] || cells[index] == 2) continue;
                        var other = drawn[index];
                        if (other != null && building.Adjoining.Contains(other) && cells[index] == 7)
                        {
                            MarkSharedWall(index, building, other);
                            continue;
                        }
                        Put(x, y, tile.Value, building.Feature);
                        drawn[index] = building;
                        if (other != null && building.Adjoining.Contains(other) && tile.Value == 7)
                            MarkSharedWall(index, building, other);
                    }
                }
            }

            JoinWalls(drawn);
            foreach (var building in buildings)
            {
                var shift = building.Offset;
                var walls = building.Tiles.Keys.Select(p => (X: p.X + shift.X, Y: p.Y + shift.Y))
                    .Where(p => drawn[p.Y * width + p.X] == building &&
                        this[p.X, p.Y] == 7 && !sharedWalls.ContainsKey(p.Y * width + p.X)).ToList();
                var outline = building.Outline.Select(p => (p.X + shift.X, p.Y + shift.Y)).ToArray();
                PlaceEntrance(building.Feature, outline, walls);
            }
        }

        private bool Fits(List<BuildingShape> group, (int X, int Y) offset, BuildingShape[] claimed, int clearance)
        {
            foreach (var building in group)
            {
                // Keep clipped buildings fixed so they still line up with the map boundary.
                if (offset != (0, 0) && (building.Left < 1 || building.Bottom < 1 ||
                    building.Right > width - 1 || building.Top > height - 1)) return false;
                foreach (var cell in building.Tiles.Keys)
                {
                    int x = cell.X + offset.X, y = cell.Y + offset.Y;
                    if (x < 1 || y < 1 || x >= width - 1 || y >= height - 1 ||
                        (this[x, y] == 2 && this[cell.X, cell.Y] != 2)) return false;
                    for (int dx = -clearance; dx <= clearance; dx++)
                    for (int dy = -clearance; dy <= clearance; dy++)
                        if (claimed[(y + dy) * width + x + dx] != null) return false;
                }
            }
            return true;
        }

        private void JoinWalls(BuildingShape[] drawn)
        {
            // Collapse the later building's inner wall only where the adjoining house still supplies a solid wall.
            for (int i = 0; i < cells.Length; i++)
            {
                var building = drawn[i];
                if (cells[i] != 7 || building == null || building.Adjoining.Count == 0 || sharedWalls.ContainsKey(i))
                    continue;
                var neighbors = Cardinal.Select(d => i + d.Y * width + d.X).ToArray();
                var common = new List<int>(2);
                bool enclosed = true;
                foreach (int neighbor in neighbors)
                {
                    var other = drawn[neighbor];
                    if (other == building) continue;
                    if (other == null || other.Feature.Id >= building.Feature.Id ||
                        !building.Adjoining.Contains(other) || cells[neighbor] != 7)
                    {
                        enclosed = false;
                        break;
                    }
                    common.Add(neighbor);
                }
                if (!enclosed || common.Count == 0 || !neighbors.Any(n => drawn[n] == building && cells[n] == 1))
                    continue;
                cells[i] = 1;
                foreach (int neighbor in common) MarkSharedWall(neighbor, building, drawn[neighbor]);
            }
        }

        private static bool HasSharedEdge(BuildingShape a, BuildingShape b)
        {
            // OSM coordinates are quantized to about a centimetre. Require a shared edge, not a shared corner.
            const double tolerance = 0.03;
            if (a.Right + tolerance < b.Left || b.Right + tolerance < a.Left ||
                a.Top + tolerance < b.Bottom || b.Top + tolerance < a.Bottom) return false;
            for (int i = 1; i < a.Outline.Length; i++)
            {
                var start = a.Outline[i - 1];
                double x = a.Outline[i].X - start.X, y = a.Outline[i].Y - start.Y;
                double length = Math.Sqrt(x * x + y * y);
                if (length < 0.5) continue;
                x /= length;
                y /= length;
                for (int j = 1; j < b.Outline.Length; j++)
                {
                    var from = (X: b.Outline[j - 1].X - start.X, Y: b.Outline[j - 1].Y - start.Y);
                    var to = (X: b.Outline[j].X - start.X, Y: b.Outline[j].Y - start.Y);
                    if (Math.Abs(from.X * y - from.Y * x) > tolerance ||
                        Math.Abs(to.X * y - to.Y * x) > tolerance) continue;
                    double low = from.X * x + from.Y * y, high = to.X * x + to.Y * y;
                    if ((high - low) * a.Winding * b.Winding >= 0) continue;
                    if (Math.Min(length, Math.Max(low, high)) - Math.Max(0, Math.Min(low, high)) >= 0.5)
                        return true;
                }
            }
            return false;
        }
    }
}

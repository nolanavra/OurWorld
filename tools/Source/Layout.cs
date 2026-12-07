using System;
using System.Collections.Generic;
using System.Linq;

namespace EarthGIS
{
    internal sealed partial class Layout
    {
        public const double MetresPerDegree = 111195.08;
        private readonly int width;
        private readonly int height;
        private readonly GeoPoint center;
        private readonly double eastScale;
        private readonly byte[] cells;
        private readonly bool[] available;
        private readonly Feature[] owners;
        internal readonly bool[] Footprints;
        private (int X, int Y)[] frontage;
        private static readonly (int X, int Y)[] Cardinal = { (-1, 0), (1, 0), (0, -1), (0, 1) };

        public double LonRadius => width / (2 * eastScale);
        public double LatRadius => height / (2 * MetresPerDegree);
        public (int X, int Y)? Start { get; private set; }
        public byte this[int x, int y] => cells[y * width + x];
        public Feature Owner(int x, int y) => owners?[y * width + x];
        public static bool IsPavedRoad(byte kind) => kind is 3 or 4 or 10 or 11 or 12;
        public static bool IsSidewalk(byte kind) => kind is 9 or 15;
        public bool IsDeveloped(int x, int y) => this[x, y] is 1 or 2 or 7 or 8 || IsSidewalk(this[x, y]) || IsPavedRoad(this[x, y]);

        public Layout(int width, int height, GeoPoint center, Func<int, int, bool> available,
            bool trackBuildings = false, bool trackFootprints = false)
        {
            this.width = width;
            this.height = height;
            this.center = center;
            eastScale = EastScale(center.Lat);
            cells = new byte[width * height];
            if (trackBuildings) owners = new Feature[cells.Length];
            if (trackFootprints) Footprints = new bool[cells.Length];
            this.available = new bool[cells.Length];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                this.available[y * width + x] = available(x, y);
        }

        public static double EastScale(double latitude) =>
            MetresPerDegree * Math.Max(0.01, Math.Cos(latitude * Math.PI / 180));

        public GeoPoint Location(int x, int y) => new GeoPoint(
            GeoPoint.Wrap(center.Lon + (x + 0.5 - width / 2.0) / eastScale),
            center.Lat + (y + 0.5 - height / 2.0) / MetresPerDegree);

        public void Draw(IEnumerable<Feature> features, bool ensureExit = true)
        {
            var buildings = new List<BuildingShape>();
            foreach (Feature feature in features.OrderBy(f => Priority(f.Kind)).ThenBy(f => f.Id))
            {
                var paths = feature.Paths.Select(path => path.Select(Project).ToArray()).ToArray();
                switch (feature.Kind)
                {
                    case 1:
                        var building = RasterizeBuilding(feature, paths);
                        if (building.Tiles.Count > 0) buildings.Add(building);
                        break;
                    case 2: FillPolygon(paths, 2); break;
                    case 3: Line(paths[0], 5, 3, oneSidedTie: true); break;
                    case 4: Line(paths[0], 3, 4, oneSidedTie: true); break;
                    case 5: Line(paths[0], 0.7, 5); break;
                    case 9: Line(paths[0], 1.5, 9, oneSidedTie: true); break;
                    case 10: Line(paths[0], 2, 10); break;
                    case 11: FillPolygon(paths, 11); break;
                    case 12: Line(paths[0], 2, 12); break;
                    case 15: Line(paths[0], 1, 15); break;
                    case 6:
                        Put((int)paths[0][0].X, (int)paths[0][0].Y, 6);
                        break;
                }
            }
            if (buildings.Count > 0)
            {
                frontage = Enumerable.Range(0, cells.Length).Where(i => cells[i] is 3 or 4 or 11)
                    .Select(i => (i % width, i / width)).ToArray();
                PlaceBuildings(buildings);
            }
            if (ensureExit) EnsureExit();
        }

        private static int Priority(byte kind) => kind switch
        {
            5 => 0, 6 => 1, 11 => 2, 10 or 12 => 3, 4 => 4, 3 => 5, 9 or 15 => 6, 2 => 7, _ => 8
        };

        internal (double X, double Y) Project(GeoPoint p) =>
            (GeoPoint.Wrap(p.Lon - center.Lon) * eastScale + width / 2.0,
                (p.Lat - center.Lat) * MetresPerDegree + height / 2.0);

        private void Put(int x, int y, byte kind, Feature owner = null)
        {
            if ((uint)x >= width || (uint)y >= height) return;
            int index = y * width + x;
            if (Footprints != null && owner != null) Footprints[index] = true;
            if (available[index])
            {
                cells[index] = kind;
                if (owners != null) owners[index] = owner;
            }
        }

        private void Line((double X, double Y)[] path, double radius, byte kind, bool oneSidedTie = false)
        {
            for (int i = 1; i < path.Length; i++)
            {
                var a = path[i - 1];
                var b = path[i];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double length2 = dx * dx + dy * dy;
                int right = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(a.X, b.X) + radius));
                int top = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(a.Y, b.Y) + radius));
                for (int y = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, b.Y) - radius)); y <= top; y++)
                for (int x = Math.Max(0, (int)Math.Floor(Math.Min(a.X, b.X) - radius)); x <= right; x++)
                {
                    double px = x + 0.5 - a.X, py = y + 0.5 - a.Y;
                    double t = length2 == 0 ? 0 : Math.Clamp((px * dx + py * dy) / length2, 0, 1);
                    double distance = (px - dx * t) * (px - dx * t) + (py - dy * t) * (py - dy * t);
                    double delta = distance - radius * radius;
                    double signedSide = (dx * py - dy * px) * (dx < 0 || (dx == 0 && dy < 0) ? -1 : 1);
                    if (oneSidedTie ? (delta < -1e-6 || (Math.Abs(delta) <= 1e-6 && signedSide >= 0)) : delta <= 0)
                        Put(x, y, kind);
                }
            }
        }

        private BuildingShape RasterizeBuilding(Feature feature, (double X, double Y)[][] rings)
        {
            var outline = rings[0];
            var building = new BuildingShape(feature, outline);
            int left = Math.Max(1, (int)Math.Floor(building.Left));
            int right = Math.Min(width - 2, (int)Math.Ceiling(building.Right));
            int bottom = Math.Max(1, (int)Math.Floor(building.Bottom));
            int top = Math.Min(height - 2, (int)Math.Ceiling(building.Top));
            var walls = new List<(int X, int Y)>();
            bool Inside(double x, double y)
            {
                bool inside = false;
                foreach (var ring in rings)
                    inside ^= InRing(ring, x, y);
                return inside;
            }
            for (int y = bottom; y <= top; y++)
            for (int x = left; x <= right; x++)
            {
                if (!Inside(x + 0.5, y + 0.5)) continue;
                bool wall = !Inside(x - 0.5, y + 0.5) || !Inside(x + 1.5, y + 0.5) ||
                    !Inside(x + 0.5, y - 0.5) || !Inside(x + 0.5, y + 1.5);
                building.Tiles[(x, y)] = wall ? (byte)7 : (byte)1;
                if (wall) walls.Add((x, y));
            }
            var boundary = walls.ToHashSet();
            foreach (var wall in walls)
            {
                for (int dx = -1; dx <= 1; dx += 2)
                {
                    if (!boundary.Contains((wall.X + dx, wall.Y + 1))) continue;
                    var across = (X: wall.X + dx, Y: wall.Y);
                    var above = (X: wall.X, Y: wall.Y + 1);
                    if (CanFill(across)) building.Tiles[across] = 7;
                    else if (CanFill(above)) building.Tiles[above] = 7;
                }
            }
            return building;

            bool CanFill((int X, int Y) p) =>
                !InRing(outline, p.X + 0.5, p.Y + 0.5) && this[p.X, p.Y] != 2;
        }

        private void PlaceEntrance(Feature feature, (double X, double Y)[] outline, List<(int X, int Y)> walls)
        {
            if (walls.Count == 0) return;
            double area = 0;
            for (int i = 1; i < outline.Length; i++)
                area += outline[i - 1].X * outline[i].Y - outline[i].X * outline[i - 1].Y;
            double winding = area >= 0 ? 1 : -1;
            double bestDistance = double.PositiveInfinity, bestLength = 0;
            (int X, int Y)? door = null;
            for (int i = 1; i < outline.Length; i++)
            {
                var a = outline[i - 1];
                var b = outline[i];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1) continue;
                double nx = winding * dy / length, ny = -winding * dx / length;
                double mx = (a.X + b.X) / 2, my = (a.Y + b.Y) / 2;
                (int X, int Y)? candidate = null;
                double midpointDistance = double.PositiveInfinity;
                foreach (var wall in walls)
                {
                    if (this[wall.X, wall.Y] != 7) continue;
                    double wx = wall.X + 0.5 - mx, wy = wall.Y + 0.5 - my;
                    double distance = wx * wx + wy * wy;
                    if (distance >= midpointDistance || Math.Abs(wx * nx + wy * ny) > 1.5 ||
                        Math.Abs(wx * ny - wy * nx) > length / 2) continue;
                    foreach (var side in Cardinal)
                    {
                        if (side.X * nx + side.Y * ny <= 0.01 ||
                            this[wall.X - side.X, wall.Y - side.Y] != 1) continue;
                        int x = wall.X + side.X, y = wall.Y + side.Y;
                        if (!available[y * width + x] || InRing(outline, x + 0.5, y + 0.5) ||
                            !(this[x, y] is 0 or 5 || IsSidewalk(this[x, y]) || IsPavedRoad(this[x, y]))) continue;
                        candidate = wall;
                        midpointDistance = distance;
                        break;
                    }
                }
                if (!candidate.HasValue) continue;
                double nearest = double.PositiveInfinity;
                foreach (var paved in frontage)
                {
                    double px = paved.X + 0.5 - mx, py = paved.Y + 0.5 - my;
                    if (px * nx + py * ny > 0) nearest = Math.Min(nearest, px * px + py * py);
                }
                if (nearest > bestDistance || (nearest == bestDistance && length <= bestLength)) continue;
                bestDistance = nearest;
                bestLength = length;
                door = candidate;
            }
            if (door is { } spot) Put(spot.X, spot.Y, 8, feature);
        }

        private static bool InRing((double X, double Y)[] ring, double x, double y)
        {
            bool inside = false;
            for (int i = 1; i < ring.Length; i++)
            {
                var a = ring[i - 1];
                var b = ring[i];
                if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        private void FillPolygon((double X, double Y)[][] rings, byte kind)
        {
            int bottom = Math.Max(0, (int)Math.Floor(rings[0].Min(p => p.Y)));
            int top = Math.Min(height - 1, (int)Math.Ceiling(rings[0].Max(p => p.Y)));
            var crossings = new List<double>();
            for (int row = bottom; row <= top; row++)
            {
                double y = row + 0.5;
                crossings.Clear();
                foreach (var ring in rings)
                for (int i = 1; i < ring.Length; i++)
                {
                    var a = ring[i - 1];
                    var b = ring[i];
                    if ((a.Y > y) != (b.Y > y))
                        crossings.Add(a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
                }
                crossings.Sort();
                for (int i = 1; i < crossings.Count; i += 2)
                {
                    int left = Math.Max(0, (int)Math.Ceiling(crossings[i - 1] - 0.5));
                    int right = Math.Min(width, (int)Math.Ceiling(crossings[i] - 0.5));
                    for (int x = left; x < right; x++) Put(x, row, kind);
                }
            }
            if (kind != 2) return;
            // Center sampling handles interiors. Boundary intersections retain sub-cell ponds.
            foreach (var ring in rings)
            for (int i = 1; i < ring.Length; i++)
            {
                var a = ring[i - 1];
                var b = ring[i];
                int right = Math.Min(width - 1, (int)Math.Floor(Math.Max(a.X, b.X)));
                int upper = Math.Min(height - 1, (int)Math.Floor(Math.Max(a.Y, b.Y)));
                for (int y = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, b.Y))); y <= upper; y++)
                for (int x = Math.Max(0, (int)Math.Floor(Math.Min(a.X, b.X))); x <= right; x++)
                {
                    double low = 0, high = 1;
                    if (Clip(a.X, b.X - a.X, x, ref low, ref high) &&
                        Clip(a.Y, b.Y - a.Y, y, ref low, ref high) && high > low)
                        Put(x, y, kind);
                }
            }
        }

        private static bool Clip(double start, double delta, int cell, ref double low, ref double high)
        {
            const double inset = 1e-7;
            double min = cell + inset, max = cell + 1 - inset;
            if (delta == 0) return start >= min && start <= max;
            double a = (min - start) / delta, b = (max - start) / delta;
            low = Math.Max(low, Math.Min(a, b));
            high = Math.Min(high, Math.Max(a, b));
            return high > low;
        }

        internal void EnsureExit(Func<int, int, bool> dry = null, Func<int, int, bool> canStart = null,
            (int X, int Y)? preferred = null)
        {
            // Work inward from dry map edges. Water cells are never changed to create a route.
            int middleX = preferred?.X ?? width / 2, middleY = preferred?.Y ?? height / 2;
            int bestDistance = int.MaxValue;
            Start = null;
            var seen = new bool[cells.Length];
            var queue = new Queue<int>();
            void Visit(int x, int y)
            {
                if ((uint)x >= width || (uint)y >= height) return;
                int index = y * width + x;
                if (seen[index] || !available[index] || cells[index] is 2 or 7 || dry?.Invoke(x, y) == false)
                    return;
                seen[index] = true;
                queue.Enqueue(index);
            }
            for (int x = 0; x < width; x++) { Visit(x, 0); Visit(x, height - 1); }
            for (int y = 1; y + 1 < height; y++) { Visit(0, y); Visit(width - 1, y); }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                int x = i % width, y = i / width;
                Visit(x - 1, y);
                Visit(x + 1, y);
                Visit(x, y - 1);
                Visit(x, y + 1);
                if (x < 7 || y < 7 || x >= width - 7 || y >= height - 7 ||
                    cells[i] == 8 || canStart?.Invoke(x, y) == false) continue;
                int distance = (x - middleX) * (x - middleX) + (y - middleY) * (y - middleY);
                if (distance >= bestDistance) continue;
                Start = (x, y);
                bestDistance = distance;
            }
        }
    }
}

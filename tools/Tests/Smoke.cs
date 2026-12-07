using System;
using System.IO;
using System.Linq;
using System.Globalization;
using EarthGIS;

internal static class Smoke
{
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--pack")
        {
            if (args.Length < 4 || (args.Length - 1) % 3 != 0)
                throw new ArgumentException("Use --pack directory longitude latitude [directory longitude latitude ...]");
            for (int i = 1; i < args.Length; i += 3)
            {
                var pack = new Pack(args[i]);
                var site = new GeoPoint(double.Parse(args[i + 1], CultureInfo.InvariantCulture),
                    double.Parse(args[i + 2], CultureInfo.InvariantCulture));
                var map = new Layout(250, 250, site, (_, _) => true);
                map.Draw(pack.Query(site, map.LonRadius, map.LatRadius));
                var localCounts = Counts(map);
                Console.WriteLine($"{pack.Id} {pack.Snapshot}: {pack.ValidateFiles()} files verified, " +
                    $"covered={pack.Covers(site)}, road cells={localCounts[3] + localCounts[4] + localCounts[10] + localCounts[12]}, " +
                    $"walls={localCounts[7]}, doors={localCounts[8]}, water cells={localCounts[2]}, dry start={map.Start.HasValue}");
            }
            return;
        }
        var center = new GeoPoint(-83, 40);
        var fixture = new Pack(args[0]);
        var layout = new Layout(250, 250, center, (_, _) => true);
        var features = fixture.Query(center, layout.LonRadius, layout.LatRadius).ToArray();
        Require(features.Length == 4, "Features deduplicated across four chunks");
        Require(features.Single(f => f.Kind == 1).Paths.Length == 2, "Multipolygon courtyard");
        Require(fixture.Roads().Length == 1, "Major-road summary");
        layout.Draw(features);
        var counts = Counts(layout);
        Require(counts[3] > 100 && counts[7] > 40 && counts[8] > 0 && counts[6] == 1,
            "Road, walls, door and passive utility pole");
        Require(layout[125, 155] == 0, "Unpaved courtyard");
        CheckOutwardCorners(center);
        CheckStreetsAndEntrance(center);
        CheckTransportWidths(center);
        CheckBuildingOverPavement(center);
        CheckBuildingOwnership(center);
        CheckCloseBuildings(center);
        CheckPonds(center);
        var duplicate = new Layout(250, 250, center, (_, _) => true);
        duplicate.Draw(features.Reverse());
        for (int z = 0; z < 250; z++)
        for (int x = 0; x < 250; x++)
            Require(layout[x, z] == duplicate[x, z], "Deterministic layout");
        Require(!fixture.Covers(new GeoPoint(-135, 65)), "Uncovered tile");
        CheckCorruption(args[0], center, layout);

        if (args.Length > 1)
        {
            var ohio = new Pack(args[1]);
            Require(ohio.Roads().Length > 1000, "Ohio world-road summary");
            CheckOhio(ohio, new GeoPoint(-83.0010, 39.9640), true);
            CheckOhio(ohio, new GeoPoint(-82.135871, 40.564853), false);
            var lake = new Layout(250, 250, new GeoPoint(-82.2, 41.9), (_, _) => true);
            lake.Draw(ohio.Query(new GeoPoint(-82.2, 41.9), lake.LonRadius, lake.LatRadius));
            Require(Counts(lake)[2] > 50000, "Shared Lake Erie geometry resolves");
            if (ohio.Schema >= 5)
            {
                var site = new GeoPoint(-83.0004306, 39.9621289);
                var fixtureWindow = new Layout(250, 250, site, (_, _) => true);
                var points = ohio.Query(site, fixtureWindow.LonRadius, fixtureWindow.LatRadius)
                    .Where(feature => feature.Kind is 13 or 14 && feature.Paths[0][0] is var point &&
                        Math.Abs(point.Lat - site.Lat) <= fixtureWindow.LatRadius &&
                        Math.Abs(point.Lon - site.Lon) <= fixtureWindow.LonRadius).ToArray();
                Require(points.Any(feature => feature.Kind == 13) && points.Any(feature => feature.Kind == 14),
                    "The Ohio pack retains mapped streetlight and hydrant points in their real map window");
            }
        }
        if (args.Length > 2)
        {
            var elevation = new Elevation(args[2]);
            Require(elevation.Sample(new GeoPoint(-78.888275, 42.906288)) is > 170 and < 240,
                "Buffalo elevation in metres");
            Require(elevation.Sample(new GeoPoint(-83.001, 39.964)) is > 195 and < 260,
                "Columbus elevation in metres");
        }
        if (args.Length > 3)
        {
            var climate = new ClimateGrid(Path.Combine(args[3], "climate.gz"));
            Require(climate.BiomeAt(new GeoPoint(-78.888275, 42.906288)) == "TemperateForest", "Buffalo climate");
            Require(climate.BiomeAt(new GeoPoint(25, 24)) == "Desert", "Sahara climate");
            Require(climate.BiomeAt(new GeoPoint(-63, -4)) == "TropicalRainforest", "Amazon climate");
            Require(climate.BiomeAt(new GeoPoint(100, -80)) == "IceSheet", "Antarctic climate");
            using var cover = new LandCover(Path.Combine(args[3], "land-cover.zip"));
            Require(cover.Sample(new GeoPoint(-78.888275, 42.906288)) != 0, "Buffalo land cover present");
            Require(cover.Sample(new GeoPoint(-82.135871, 40.564853)) != 0, "Ohio land cover present");
            Require(cover.Sample(new GeoPoint(25, 24)) == 0, "Missing regional land cover stays missing");
        }
        if (args.Length > 4)
        {
            var buffalo = new Pack(args[4]);
            var pin = new GeoPoint(-78.888275, 42.906288);
            Require(buffalo.Schema >= 3, "Building-use pack schema");
            Require(buffalo.Query(pin, 0.002, 0.002).Any(feature => feature.Kind == 1 && feature.Use == 1),
                "Residential building uses survive the Buffalo import");
            if (buffalo.Schema >= 6)
                Require(buffalo.Query(pin, 0.14, 0.14).Any(feature => feature.Kind == 1 && feature.WallMaterial != 0),
                    "Mapped facade materials survive the Buffalo import");
        }
        Console.WriteLine("GIS smoke checks passed.");
    }

    private static void CheckCloseBuildings(GeoPoint center)
    {
        GeoPoint p(double x, double y) => new GeoPoint(center.Lon + (x - 25) / Layout.EastScale(center.Lat),
            center.Lat + (y - 25) / Layout.MetresPerDegree);
        Feature rect(long id, double x, double end) => new Feature { Kind = 1, Id = id,
            Paths = new[] { new[] { p(x, 12), p(end, 12), p(end, 24), p(x, 24), p(x, 12) } } };
        var close = new Layout(50, 50, center, (_, _) => true, trackBuildings: true);
        var a = rect(1, 10, 20.15);
        var b = rect(2, 20.35, 30);
        close.Draw(new[] { a, b }, ensureExit: false);
        Require(close[19, 17] is 7 or 8 && close[20, 17] == 0 && close[21, 17] is 7 or 8 &&
            close.Owner(21, 17) == b && close.Owner(30, 17) == b,
            "Buildings separated in GIS get one clear cell without shrinking their footprints");

        a = rect(1, 10, 20);
        b = rect(2, 20, 30);
        var joined = new Layout(50, 50, center, (_, _) => true, trackBuildings: true);
        joined.Draw(new[] { a, b }, ensureExit: false);
        Require(Enumerable.Range(13, 10).All(y => joined[19, y] == 7 && joined[20, y] == 1 &&
            joined.SharesWall(19, y, a) && joined.SharesWall(19, y, b)),
            "Adjoining buildings use one wall and share it for interior generation");
        Require(new[] { a, b }.All(feature => Enumerable.Range(0, 50).Any(x => Enumerable.Range(0, 50)
            .Any(y => joined[x, y] == 8 && joined.Owner(x, y) == feature))), "Adjoining houses retain separate entrances");

        var diagonalA = new Feature { Kind = 1, Id = 1, Paths = new[] {
            new[] { p(8, 20), p(17, 11), p(26, 20), p(17, 29), p(8, 20) } } };
        var diagonalB = new Feature { Kind = 1, Id = 2, Paths = new[] {
            new[] { p(17, 29), p(26, 20), p(35, 29), p(26, 38), p(17, 29) } } };
        var diagonal = new Layout(50, 50, center, (_, _) => true, trackBuildings: true);
        diagonal.Draw(new[] { diagonalA, diagonalB }, ensureExit: false);
        Require(Enumerable.Range(0, 50).Any(x => Enumerable.Range(0, 50)
            .Any(y => diagonal.SharesWall(x, y, diagonalA) && diagonal.SharesWall(x, y, diagonalB))),
            "Diagonal neighbors also share a party wall");
        for (int y = 1; y < 49; y++)
        for (int x = 1; x < 49; x++)
            if (diagonal[x, y] == 1 && diagonal.Owner(x, y) == diagonalA)
                Require(new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) }.All(p =>
                    diagonal[p.Item1, p.Item2] != 1 || diagonal.Owner(p.Item1, p.Item2) != diagonalB),
                    "Diagonal party wall keeps the interiors separate");
    }

    private static void CheckBuildingOwnership(GeoPoint center)
    {
        var layout = new Layout(50, 50, center, (_, _) => true, trackBuildings: true, trackFootprints: true);
        GeoPoint p(int x, int y) => new GeoPoint(center.Lon + (x - 25) / Layout.EastScale(center.Lat),
            center.Lat + (y - 25) / Layout.MetresPerDegree);
        GeoPoint[] square(int x, int y, int endX, int endY) =>
            new[] { p(x, y), p(endX, y), p(endX, endY), p(x, endY), p(x, y) };
        var first = new Feature { Kind = 1, Id = 1, Use = 1,
            Paths = new[] { square(5, 5, 30, 30), square(10, 10, 16, 16) } };
        var second = new Feature { Kind = 1, Id = 2, Use = 2, Paths = new[] { square(25, 25, 40, 40) } };
        layout.Draw(new[] { first, second }, ensureExit: false);
        Require(layout.Owner(12, 12) == null, "Courtyard has no interior owner");
        Require(!layout.Footprints[12 * 50 + 12] && layout.Footprints[20 * 50 + 20],
            "Geyser exclusion covers building interiors while preserving open courtyards");
        Require(layout.Owner(20, 20) == first && layout.Owner(27, 27) == second,
            "Footprint ownership follows the surviving raster at overlaps");
        Require(Enumerable.Range(0, 50).Any(x => Enumerable.Range(0, 50)
            .Any(y => layout[x, y] == 8 && layout.Owner(x, y) == first)), "Exterior door keeps its building ID");
    }

    private static void CheckStreetsAndEntrance(GeoPoint center)
    {
        var layout = new Layout(50, 50, center, (_, _) => true);
        GeoPoint p(double x, double y) => new GeoPoint(center.Lon + (x - 25) / Layout.EastScale(center.Lat),
            center.Lat + (y - 25) / Layout.MetresPerDegree);
        GeoPoint[] rectangle(int x, int y, int endX, int endY) =>
            new[] { p(x, y), p(endX, y), p(endX, endY), p(x, endY), p(x, y) };
        layout.Draw(new[]
        {
            new Feature { Kind = 4, Paths = new[] { new[] { p(1, 30.5), p(49, 30.5) } } },
            new Feature { Kind = 9, Paths = new[] { new[] { p(1, 26), p(49, 26) } } },
            new Feature { Kind = 10, Paths = new[] { new[] { p(1, 4.5), p(49, 4.5) } } },
            new Feature { Kind = 12, Paths = new[] { new[] { p(1, 45.5), p(49, 45.5) } } },
            new Feature { Kind = 11, Paths = new[] { rectangle(12, 8, 29, 11) } },
            new Feature { Kind = 1, Paths = new[] { rectangle(14, 14, 27, 23) } }
        }, ensureExit: false);
        Require(Enumerable.Range(0, 50).Count(y => layout[20, y] == 4) == 6, "Residential road is six cells wide");
        Require(layout[20, 26] == 9 && layout[20, 9] == 11 && layout[20, 4] == 10,
            "Concrete sidewalk, parking polygon and asphalt service road remain distinct");
        Require(layout[20, 45] == 12 && layout.IsDeveloped(20, 45) && Layout.IsPavedRoad(layout[20, 45]),
            "Driveways keep their feature class and protect their ground");
        Require(Enumerable.Range(0, 50).Count(y => layout[20, y] == 12) ==
            Enumerable.Range(0, 50).Count(y => layout[20, y] == 10), "Driveways retain the service-road width");
        Require(layout[20, 14] == 8 && layout[20, 22] == 7,
            "Door is centered on the wall facing the closer parking lot");
    }

    private static void CheckTransportWidths(GeoPoint center)
    {
        var layout = new Layout(50, 50, center, (_, _) => true);
        GeoPoint p(double x, double y) => new GeoPoint(center.Lon + (x - 25) / Layout.EastScale(center.Lat),
            center.Lat + (y - 25) / Layout.MetresPerDegree);
        Feature line(byte kind, double y) => new Feature { Kind = kind, Paths = new[] { new[] { p(3, y), p(45, y) } } };
        layout.Draw(new[] { line(3, 10.5), line(9, 24.5), line(15, 34.25), line(10, 43.25) }, ensureExit: false);
        int Width(byte kind) => Enumerable.Range(0, 50).Count(y => layout[20, y] == kind);
        Require(Width(3) == 10 && Width(9) == 3 && Width(15) == 2 && Width(10) == 4,
            "Major road and sidewalk gain one tile while crossings and service roads keep their width");
    }

    private static void CheckBuildingOverPavement(GeoPoint center)
    {
        var layout = new Layout(50, 50, center, (_, _) => true);
        GeoPoint p(double x, double y) => new GeoPoint(center.Lon + (x - 25) / Layout.EastScale(center.Lat),
            center.Lat + (y - 25) / Layout.MetresPerDegree);
        GeoPoint[] rectangle(int x, int y, int endX, int endY) =>
            new[] { p(x, y), p(endX, y), p(endX, endY), p(x, endY), p(x, y) };
        layout.Draw(new[]
        {
            new Feature { Kind = 1, Paths = new[] { rectangle(14, 14, 27, 23) } },
            new Feature { Kind = 10, Paths = new[] { new[] { p(5, 18.5), p(40, 18.5) } } },
            new Feature { Kind = 9, Paths = new[] { new[] { p(8.5, 12), p(8.5, 24) } } },
            new Feature { Kind = 9, Paths = new[] { new[] { p(19.5, 9), p(19.5, 28) } } },
            new Feature { Kind = 11, Paths = new[] { rectangle(22, 20, 39, 29) } }
        }, ensureExit: false);
        Require(layout[6, 18] == 10 && layout[8, 18] == 9, "Sidewalk is painted over the road");
        Require(layout[14, 18] is 7 or 8 && layout[26, 18] is 7 or 8 &&
            layout[20, 18] == 1 && layout[24, 22] is 7 or 8 && layout[30, 25] == 11,
            "Building shell and floor cover the drive-through and parking overlap");
        Require(layout[19, 12] == 9 && layout[19, 14] is 7 or 8 && layout[19, 20] == 1,
            "Building walls and floors cover the sidewalk where it enters the footprint");
    }

    private static void CheckPonds(GeoPoint center)
    {
        var layout = new Layout(50, 50, center, (_, _) => true);
        GeoPoint p(double x, double y) => new GeoPoint(center.Lon + (x - 25) / Layout.EastScale(center.Lat),
            center.Lat + (y - 25) / Layout.MetresPerDegree);
        GeoPoint[] square(double x, double y, double side) =>
            new[] { p(x, y), p(x + side, y), p(x + side, y + side), p(x, y + side), p(x, y) };
        layout.Draw(new[]
        {
            new Feature { Kind = 2, Id = 300, Paths = new[] { square(7.05, 7.05, .1) } },
            new Feature { Kind = 2, Id = 301, Paths = new[] { square(15, 15, 20), square(22, 22, 6) } }
        });
        Require(layout[7, 7] == 2, "Pond smaller than one cell is retained");
        Require(layout[25, 25] == 0, "Pond island stays dry");
        Require(layout.Start is { } start && (start.X < 15 || start.X >= 35 || start.Y < 15 || start.Y >= 35),
            "Start remains connected to an edge without cutting through water");
        Require(layout[20, 25] == 2 && layout[29, 25] == 2, "Mapped water survives start placement");
    }

    private static void CheckOutwardCorners(GeoPoint center)
    {
        var layout = new Layout(40, 40, center, (_, _) => true);
        GeoPoint p(int x, int y) => new GeoPoint(center.Lon + (x - 20.0) / Layout.EastScale(center.Lat),
            center.Lat + (y - 20.0) / Layout.MetresPerDegree);
        layout.Draw(new[]
        {
            new Feature { Kind = 1, Id = 100, Paths = new[] {
                new[] { p(8, 20), p(20, 8), p(32, 20), p(20, 32), p(8, 20) }
            } }
        }, ensureExit: false);
        int outsideWalls = 0;
        for (int y = 0; y < 40; y++)
        for (int x = 0; x < 40; x++)
            if (layout[x, y] == 7 && Math.Abs(x + 0.5 - 20) + Math.Abs(y + 0.5 - 20) > 12) outsideWalls++;
        Require(outsideWalls > 0 && layout[20, 20] == 1, "Diagonal wall corners fill outward and retain the interior");
    }

    private static void CheckCorruption(string source, GeoPoint center, Layout layout)
    {
        var scratch = Directory.CreateTempSubdirectory("earthgis-test");
        try
        {
            foreach (string path in Directory.EnumerateFiles(source))
                File.Copy(path, Path.Combine(scratch.FullName, Path.GetFileName(path)));
            foreach (string path in Directory.EnumerateFiles(scratch.FullName, "*.gz"))
                File.WriteAllBytes(path, new byte[] { 0, 1, 2 });
            var corrupted = new Pack(scratch.FullName);
            try
            {
                corrupted.Query(center, layout.LonRadius, layout.LatRadius).ToArray();
            }
            catch (InvalidDataException)
            {
                var fallback = new Pack(source);
                int errors = 0;
                var recovered = Pack.ReadOverlaps(new[] { corrupted, fallback }, center, layout.LonRadius,
                    layout.LatRadius, (_, _) => errors++, out var readable);
                Require(errors == 1 && readable.SequenceEqual(new[] { fallback }) && recovered.Length == 4,
                    "A corrupt overlapping pack does not hide a readable pack");
                return;
            }
            throw new InvalidDataException("Corrupt chunk should fail before layout application.");
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static void CheckOhio(Pack ohio, GeoPoint center, bool city)
    {
        var layout = new Layout(250, 250, center, (_, _) => true);
        layout.Draw(ohio.Query(center, layout.LonRadius, layout.LatRadius));
        int[] counts = Counts(layout);
        Require(ohio.Covers(center), "Ohio coverage");
        Require(counts[3] + counts[4] > 0, "Ohio roads");
        if (city) Require(counts[3] + counts[4] > 0 && counts[7] > 0, "Columbus features");
        Console.WriteLine($"Ohio {center.Lat}, {center.Lon}: road cells {counts[3] + counts[4]}, wall cells {counts[7]}");
    }

    private static int[] Counts(Layout layout)
    {
        var counts = new int[16];
        for (int z = 0; z < 250; z++)
        for (int x = 0; x < 250; x++) counts[layout[x, z]]++;
        return counts;
    }

    private static void Require(bool value, string name)
    {
        if (!value) throw new InvalidDataException(name);
    }
}

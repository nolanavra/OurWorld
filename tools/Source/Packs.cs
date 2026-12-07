using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EarthGIS
{
    internal readonly struct GeoPoint
    {
        public readonly double Lon;
        public readonly double Lat;
        public GeoPoint(double lon, double lat) { Lon = lon; Lat = lat; }
        public static double Wrap(double lon) => (lon % 360 + 540) % 360 - 180;
    }

    internal sealed class Feature
    {
        public byte Kind;
        public long Id;
        public byte Use;
        public byte WallMaterial;
        public byte FloorMaterial;
        public GeoPoint[][] Paths;
    }

    internal sealed class Pack
    {
        private const int Limit = 32 * 1024 * 1024;
        private const double Step = 0.05;
        private static readonly LinkedList<(string Key, Feature[] Features, int Bytes)> Cache = new();
        private static int cachedBytes;
        private readonly string directory;
        private readonly Dictionary<string, string> files = new();
        private readonly double[] bounds;
        private readonly Feature[] coverage;
        public readonly string Id;
        public readonly string Snapshot;
        public readonly string Fingerprint;
        public readonly int Schema;

        public Pack(string path)
        {
            directory = path;
            byte[] manifest = File.ReadAllBytes(Path.Combine(path, "manifest.txt"));
            Fingerprint = Digest(manifest);
            string[] rows = Encoding.UTF8.GetString(manifest).Split('\n').Select(row => row.TrimEnd('\r')).ToArray();
            if (rows.Length < 6 || rows[0] is not ("EGP1" or "EGP2" or "EGP3" or "EGP4" or "EGP5" or "EGP6"))
                throw new InvalidDataException("Unsupported pack schema.");
            Schema = rows[0][3] - '0';
            Id = rows[1];
            Snapshot = rows[2];
            if (Id.Contains("|") || !DateTime.TryParseExact(Snapshot, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("Invalid pack identity.");
            bounds = rows[4].Split(',').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            if (bounds.Length != 4 || bounds.Any(v => double.IsNaN(v) || double.IsInfinity(v)) ||
                bounds[0] < -180 || bounds[2] > 180 || bounds[1] < -90 || bounds[3] > 90 ||
                bounds[0] >= bounds[2] || bounds[1] >= bounds[3]) throw new InvalidDataException("Invalid bounds.");
            foreach (string row in rows.Skip(5).Where(row => row.Length > 0))
            {
                string[] fields = row.Split('\t');
                if (fields.Length != 2 || fields[1].Length != 64)
                    throw new InvalidDataException("Invalid file entry.");
                files.Add(fields[0], fields[1]);
            }
            if (!files.ContainsKey("roads.gz")) throw new InvalidDataException("Missing road summary.");
            if (files.ContainsKey("coverage.gz"))
            {
                coverage = Read("coverage.gz");
                if (coverage.Length == 0 || coverage.Any(feature => feature.Kind != 2 || feature.Paths == null ||
                    feature.Paths.Any(ring => ring.Length < 4 ||
                        ring[0].Lon != ring[^1].Lon || ring[0].Lat != ring[^1].Lat)))
                    throw new InvalidDataException("Invalid coverage outline.");
            }
        }

        public bool Covers(GeoPoint p) =>
            p.Lon >= bounds[0] && p.Lon <= bounds[2] && p.Lat >= bounds[1] && p.Lat <= bounds[3] &&
            (coverage == null || coverage.Any(polygon =>
                Inside(polygon.Paths[0], p) && !polygon.Paths.Skip(1).Any(ring => Inside(ring, p))));

        internal bool HasLocalChunk(GeoPoint point)
        {
            int x = (int)Math.Floor(GeoPoint.Wrap(point.Lon) / Step);
            int y = (int)Math.Floor(point.Lat / Step);
            return files.ContainsKey(FormattableString.Invariant($"{x}_{y}.gz"));
        }

        internal bool CoversWindow(GeoPoint center, double lonRadius, double latRadius)
        {
            double west = center.Lon - lonRadius, east = center.Lon + lonRadius;
            double south = center.Lat - latRadius, north = center.Lat + latRadius;
            if (!Covers(new GeoPoint(west, south)) || !Covers(new GeoPoint(west, north)) ||
                !Covers(new GeoPoint(east, south)) || !Covers(new GeoPoint(east, north))) return false;
            if (coverage == null) return true;
            foreach (var polygon in coverage)
            foreach (var ring in polygon.Paths)
            for (int i = 1; i < ring.Length; i++)
            {
                var a = ring[i - 1];
                var b = ring[i];
                if (Math.Max(a.Lon, b.Lon) >= west && Math.Min(a.Lon, b.Lon) <= east &&
                    Math.Max(a.Lat, b.Lat) >= south && Math.Min(a.Lat, b.Lat) <= north)
                    return false;
            }
            return true;
        }

        private static bool Inside(GeoPoint[] ring, GeoPoint p)
        {
            bool inside = false;
            for (int i = 1; i < ring.Length; i++)
            {
                var a = ring[i - 1];
                var b = ring[i];
                if ((a.Lat > p.Lat) != (b.Lat > p.Lat) &&
                    p.Lon < (b.Lon - a.Lon) * (p.Lat - a.Lat) / (b.Lat - a.Lat) + a.Lon)
                    inside = !inside;
            }
            return inside;
        }

        public bool Intersects(GeoPoint p, double lonRadius, double latRadius)
        {
            if (p.Lat + latRadius < bounds[1] || p.Lat - latRadius > bounds[3]) return false;
            for (int offset = -360; offset <= 360; offset += 360)
                if (p.Lon + offset + lonRadius >= bounds[0] && p.Lon + offset - lonRadius <= bounds[2])
                    return true;
            return false;
        }

        public IEnumerable<Feature> Query(GeoPoint center, double lonRadius, double latRadius)
        {
            int minX = (int)Math.Floor((center.Lon - lonRadius) / Step);
            int maxX = (int)Math.Floor((center.Lon + lonRadius) / Step);
            int minY = Math.Max(-1800, (int)Math.Floor((center.Lat - latRadius) / Step));
            int maxY = Math.Min(1800, (int)Math.Floor((center.Lat + latRadius) / Step));
            var seen = new HashSet<(byte, long)>();
            for (int x = minX; x <= maxX; x++)
            for (int y = minY; y <= maxY; y++)
            {
                int wrapped = (x % 7200 + 10800) % 7200 - 3600;
                foreach (Feature item in Read(FormattableString.Invariant($"{wrapped}_{y}.gz")))
                {
                    if (!seen.Add((item.Kind, item.Id))) continue;
                    if (item.Paths != null)
                    {
                        yield return item;
                        continue;
                    }
                    var shared = Read(FormattableString.Invariant($"shared_{item.Kind}_{item.Id}.gz"));
                    if (shared.Length != 1 || shared[0].Paths == null ||
                        shared[0].Kind != item.Kind || shared[0].Id != item.Id)
                        throw new InvalidDataException("Invalid shared geometry record.");
                    yield return shared[0];
                }
            }
        }

        internal static Feature[] ReadOverlaps(IEnumerable<Pack> packs, GeoPoint center, double lonRadius,
            double latRadius, Action<Pack, Exception> reportError, out List<Pack> readable)
        {
            readable = new List<Pack>();
            var features = new List<Feature>();
            var seen = new HashSet<(byte Kind, long Id)>();
            foreach (var pack in packs)
            {
                if (!pack.Intersects(center, lonRadius, latRadius)) continue;
                Feature[] region;
                try { region = pack.Query(center, lonRadius, latRadius).ToArray(); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    reportError(pack, error);
                    continue;
                }
                readable.Add(pack);
                foreach (var feature in region)
                    if (seen.Add((feature.Kind, feature.Id))) features.Add(feature);
            }
            return features.ToArray();
        }

        public Feature[] Roads()
        {
            Feature[] roads = Read("roads.gz");
            if (roads.Any(road => road.Kind != 3 || road.Paths == null))
                throw new InvalidDataException("Invalid world-road summary.");
            return roads;
        }

        internal int ValidateFiles()
        {
            _ = Roads();
            foreach (var filename in files.Keys)
            {
                if (filename == "roads.gz") continue;
                var records = Read(filename);
                if (filename.StartsWith("shared_", StringComparison.Ordinal) &&
                    (records.Length != 1 || records[0].Paths == null || filename !=
                        FormattableString.Invariant($"shared_{records[0].Kind}_{records[0].Id}.gz")))
                    throw new InvalidDataException("Invalid shared feature file " + filename);
                foreach (var feature in records)
                    if (feature.Paths == null && !files.ContainsKey(FormattableString.Invariant($"shared_{feature.Kind}_{feature.Id}.gz")))
                        throw new InvalidDataException("Missing shared feature file for " + filename);
            }
            return files.Count;
        }

        private Feature[] Read(string filename)
        {
            if (!files.TryGetValue(filename, out string checksum)) return Array.Empty<Feature>();
            string key = directory + "|" + Fingerprint + "|" + filename;
            for (var entry = Cache.First; entry != null; entry = entry.Next)
            {
                if (entry.Value.Key != key) continue;
                Cache.Remove(entry);
                Cache.AddFirst(entry);
                return entry.Value.Features;
            }
            string path = Path.Combine(directory, filename);
            if (new FileInfo(path).Length > Limit) throw new InvalidDataException("Compressed GIS file is too large.");
            byte[] compressed = File.ReadAllBytes(path);
            if (!string.Equals(Digest(compressed), checksum, StringComparison.Ordinal))
                throw new InvalidDataException("Checksum mismatch for " + filename);
            using var zip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
            using var reader = new BinaryReader(zip);
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "EGF1")
                throw new InvalidDataException("Invalid GIS record header.");
            var features = new List<Feature>();
            int bytes = 0;
            for (int marker = zip.ReadByte(); marker != -1; marker = zip.ReadByte())
            {
                int kind = marker & 127;
                if (kind is < 1 or > 15 or 7 or 8 || (kind == 12 && Schema < 4) ||
                    (kind >= 13 && Schema < 5) || (kind == 15 && Schema < 6) || (bytes += 128) > Limit)
                    throw new InvalidDataException("Invalid GIS record or decoded size limit exceeded.");
                long id = reader.ReadInt64();
                int pathCount = reader.ReadUInt16();
                if (marker != kind && pathCount == 0)
                {
                    features.Add(new Feature { Kind = (byte)kind, Id = id });
                    continue;
                }
                if (pathCount == 0 || (bytes += pathCount * 40) > Limit)
                    throw new InvalidDataException("Invalid GIS path count.");
                var paths = new GeoPoint[pathCount][];
                for (int i = 0; i < pathCount; i++)
                {
                    int count = reader.ReadInt32();
                    if (count <= 0 || count > (Limit - bytes) / 16)
                        throw new InvalidDataException("Invalid GIS vertex count.");
                    bytes += count * 16;
                    var points = new GeoPoint[count];
                    for (int j = 0; j < count; j++)
                    {
                        double lon = reader.ReadInt32() / 1e7;
                        double lat = reader.ReadInt32() / 1e7;
                        if (Math.Abs(lon) > 180 || Math.Abs(lat) > 90)
                            throw new InvalidDataException("Invalid GIS coordinate.");
                        points[j] = new GeoPoint(lon, lat);
                    }
                    paths[i] = points;
                }
                byte use = Schema >= 3 && kind == 1 ? reader.ReadByte() : (byte)0;
                byte wall = Schema >= 6 && kind == 1 ? reader.ReadByte() : (byte)0;
                byte floor = Schema >= 6 && kind == 1 ? reader.ReadByte() : (byte)0;
                if (use > 5 || wall > 9 || floor > 9) throw new InvalidDataException("Invalid GIS building attributes.");
                if (kind is 13 or 14 && (paths.Length != 1 || paths[0].Length != 1))
                    throw new InvalidDataException("Invalid GIS street fixture.");
                features.Add(new Feature { Kind = (byte)kind, Id = id, Use = use, WallMaterial = wall,
                    FloorMaterial = floor, Paths = paths });
            }
            Feature[] result = features.ToArray();
            while (cachedBytes + bytes > Limit && Cache.Last != null)
            {
                cachedBytes -= Cache.Last.Value.Bytes;
                Cache.RemoveLast();
            }
            Cache.AddFirst((key, result, bytes));
            cachedBytes += bytes;
            return result;
        }

        private static string Digest(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }
}

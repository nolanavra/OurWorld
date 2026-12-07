using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace EarthGIS
{
    internal sealed class ClimateGrid
    {
        private readonly byte[] cells;
        private readonly int width, height;

        internal ClimateGrid(string path)
        {
            using var input = new BinaryReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
            if (input.ReadUInt32() != 0x31434745) throw new InvalidDataException("Invalid climate raster.");
            width = input.ReadUInt16();
            height = input.ReadUInt16();
            if (width != 1440 || height != 720) throw new InvalidDataException("Invalid climate raster size.");
            cells = input.ReadBytes(width * height);
            if (cells.Length != width * height) throw new EndOfStreamException("Truncated climate raster.");
        }

        internal string BiomeAt(GeoPoint point)
        {
            int x = Math.Clamp((int)((point.Lon + 180) * width / 360), 0, width - 1);
            int y = Math.Clamp((int)((90 - point.Lat) * height / 180), 0, height - 1);
            return cells[y * width + x] switch
            {
                1 or 2 => "TropicalRainforest",
                3 or 6 or 7 or 8 or 9 or 10 => "AridShrubland",
                4 or 5 => "Desert",
                >= 11 and <= 18 or 21 or 22 or 25 or 26 => "TemperateForest",
                19 or 20 or 23 or 24 or 27 or 28 => "BorealForest",
                29 => "Tundra",
                30 => "IceSheet",
                _ => null
            };
        }
    }

    internal sealed class LandCover : IDisposable
    {
        private const int Side = 200;
        private readonly ZipArchive archive;
        private readonly Dictionary<(int, int), byte[]> blocks = new();
        internal bool HasArchive => archive != null;

        internal LandCover(string path)
        {
            if (!File.Exists(path)) return;
            var input = File.OpenRead(path);
            try { archive = new ZipArchive(input, ZipArchiveMode.Read); }
            catch { input.Dispose(); throw; }
        }

        public void Dispose() => archive?.Dispose();

        internal byte Sample(GeoPoint point)
        {
            double lon = point.Lon * 20, lat = point.Lat * 20;
            int x = (int)Math.Floor(lon), y = (int)Math.Floor(lat);
            if (!blocks.TryGetValue((x, y), out byte[] block))
            {
                var entry = archive?.GetEntry(FormattableString.Invariant($"{x}_{y}.bin"));
                if (entry != null)
                {
                    using var input = new BinaryReader(entry.Open());
                    if (input.ReadUInt32() != 0x314C4745) throw new InvalidDataException("Invalid land-cover block.");
                    block = input.ReadBytes(Side * Side);
                    if (block.Length != Side * Side) throw new EndOfStreamException("Truncated land-cover block.");
                }
                blocks.Add((x, y), block);
            }
            if (block == null) return 0;
            int col = Math.Min(Side - 1, (int)((lon - x) * Side));
            int row = Math.Min(Side - 1, (int)((y + 1 - lat) * Side));
            return block[row * Side + col];
        }
    }
}

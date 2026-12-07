using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace EarthGIS
{
    internal sealed class Elevation
    {
        private readonly string directory;
        private readonly Dictionary<(int, int), Block> blocks = new();
        public Elevation(string directory) => this.directory = directory;

        public float Sample(GeoPoint point)
        {
            int x = (int)Math.Floor(point.Lon * 4), y = (int)Math.Floor(point.Lat * 4);
            if (!blocks.TryGetValue((x, y), out Block block))
            {
                string path = Path.Combine(directory, FormattableString.Invariant($"{x}_{y}.gz"));
                block = File.Exists(path) ? new Block(path) : null;
                blocks.Add((x, y), block);
            }
            return block?.Sample(point.Lon * 4 - x, y + 1 - point.Lat * 4) ?? float.NaN;
        }

        private sealed class Block
        {
            private readonly int side;
            private readonly int origin;
            private readonly short[] values;

            public Block(string path)
            {
                using var input = new BinaryReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
                if (input.ReadUInt32() != 0x31454745) throw new InvalidDataException("Invalid elevation block.");
                side = input.ReadUInt16();
                if (side is not (300 or 450 or 900)) throw new InvalidDataException("Invalid elevation block dimensions.");
                origin = input.ReadInt32();
                values = new short[(side + 1) * (side + 1)];
                for (int y = 0, i = 0; y <= side; y++)
                {
                    short value = 0;
                    for (int x = 0; x <= side; x++, i++)
                    {
                        value = unchecked((short)(value + input.ReadInt16()));
                        values[i] = value;
                    }
                }
            }

            public float Sample(double x, double y)
            {
                x *= side;
                y *= side;
                int i = Math.Min((int)x, side - 1), j = Math.Min((int)y, side - 1);
                int index = j * (side + 1) + i;
                short a = values[index], b = values[index + 1];
                short c = values[index + side + 1], d = values[index + side + 2];
                if (a == short.MinValue || b == short.MinValue || c == short.MinValue || d == short.MinValue)
                    return float.NaN;
                double dx = x - i, dy = y - j;
                return (float)((origin + (a + (b - a) * dx) * (1 - dy) + (c + (d - c) * dx) * dy) / 10);
            }
        }
    }
}

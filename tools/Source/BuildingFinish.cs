using System;
using System.Linq;
using Verse;

namespace EarthGIS
{
    internal sealed class BuildingFinish
    {
        internal readonly byte Use;
        internal readonly ThingDef WallStuff;
        internal readonly TerrainDef Floor;

        internal BuildingFinish(Feature feature, Layout layout)
        {
            var outline = feature.Paths[0].Select(layout.Project).ToArray();
            double width = outline.Max(p => p.X) - outline.Min(p => p.X);
            double height = outline.Max(p => p.Y) - outline.Min(p => p.Y);
            double area = RingArea(outline) - feature.Paths.Skip(1).Sum(ring => RingArea(ring.Select(layout.Project).ToArray()));
            Use = feature.Use != 0 ? feature.Use : GuessUse(area, width, height);
            // Multipart OSM ids reserve the low 16 bits for the polygon index.
            bool alternate = (Gen.HashCombineInt((int)(feature.Id >> 16), (int)feature.Id) & 2) != 0;
            byte wall = feature.WallMaterial != 0 ? feature.WallMaterial : GuessWall(Use, area, alternate);
            byte floor = feature.FloorMaterial != 0 ? feature.FloorMaterial : GuessFloor(Use, area, alternate);
            WallStuff = DefDatabase<ThingDef>.GetNamed(wall switch
            {
                1 => "WoodLog",
                2 or 6 => "BlocksSandstone",
                5 => "BlocksLimestone",
                7 => "BlocksSlate",
                8 => "BlocksMarble",
                9 => "Steel",
                _ => "BlocksGranite"
            });
            Floor = DefDatabase<TerrainDef>.GetNamed(floor switch
            {
                1 => "AncientWoodPlankFloor",
                2 => "AncientConcrete",
                3 => "PavedTile",
                4 => "TileGranite",
                5 => "TileLimestone",
                6 => "TileSandstone",
                7 => "TileSlate",
                8 => "TileMarble",
                9 => "MetalTile",
                _ => "AncientConcrete"
            });
        }

        private static double RingArea((double X, double Y)[] ring)
        {
            double sum = 0;
            for (int i = 1; i < ring.Length; i++)
                sum += ring[i - 1].X * ring[i].Y - ring[i].X * ring[i - 1].Y;
            return Math.Abs(sum) / 2;
        }

        private static byte GuessUse(double area, double width, double height)
        {
            if (area < 42 || Math.Min(width, height) < 4) return 5;
            if (area < 185) return 1;
            return area >= 450 || Math.Max(width, height) >= 3 * Math.Min(width, height) ? (byte)3 : (byte)2;
        }

        private static byte GuessWall(byte use, double area, bool alternate) => use switch
        {
            1 when area < 105 => 1,
            1 => alternate ? (byte)2 : (byte)5,
            2 => area < 220 ? (byte)2 : (byte)3,
            3 => area < 250 ? (byte)9 : (byte)3,
            4 => alternate ? (byte)5 : (byte)7,
            5 => area < 85 ? (byte)1 : (byte)9,
            _ => 3
        };

        private static byte GuessFloor(byte use, double area, bool alternate) => use switch
        {
            1 => 1,
            2 => area < 500 ? (byte)3 : (byte)2,
            4 => alternate ? (byte)5 : (byte)7,
            5 when area < 30 => 1,
            _ => 2
        };
    }
}

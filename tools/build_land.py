"""Compile the global climate raster and regional WorldCover blocks."""
import argparse
import gzip
import math
from pathlib import Path
import struct
import zipfile

import numpy as np
import rasterio
from rasterio.enums import Resampling
from rasterio.windows import from_bounds


def climate(source, output):
    with rasterio.open(source) as raster:
        if raster.crs.to_epsg() != 4326 or tuple(raster.bounds) != (-180, -90, 180, 90):
            raise ValueError("Climate source must cover the full globe in WGS84.")
        data = raster.read(1, out_shape=(720, 1440), resampling=Resampling.mode)
    if not np.isin(data, np.arange(31)).all():
        raise ValueError("Unexpected Köppen–Geiger class codes.")
    output.write_bytes(gzip.compress(struct.pack("<4sHH", b"EGC1", 1440, 720) +
                                     data.astype("uint8").tobytes(), mtime=0))


def cover(source, output, regions):
    tiles = {}
    for w, s, e, n in regions:
        for x in range(math.floor(w * 20), math.ceil(e * 20)):
            for y in range(math.floor(s * 20), math.ceil(n * 20)):
                tile = f"N{(y // 60) * 3:02}W{-(x // 60) * 3:03}"
                tiles.setdefault(tile, set()).add((x, y))
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for tile, blocks in sorted(tiles.items()):
            path = source / f"{tile}.tif"
            if not path.exists():
                print(f"Missing WorldCover tile {tile}")
                continue
            with rasterio.open(path) as raster:
                for x, y in sorted(blocks):
                    window = from_bounds(x / 20, y / 20, (x + 1) / 20, (y + 1) / 20, raster.transform)
                    data = raster.read(1, window=window, out_shape=(200, 200), resampling=Resampling.nearest)
                    if data.any():
                        archive.writestr(f"{x}_{y}.bin", b"EGL1" + data.tobytes())
            print(f"{tile}: {len(blocks)} blocks", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    for name in ("climate", "cover"):
        command = sub.add_parser(name)
        command.add_argument("source", type=Path)
        command.add_argument("output", type=Path)
        if name == "cover":
            command.add_argument("--bounds", nargs=4, type=float, action="append", required=True)
    args = parser.parse_args()
    if args.command == "climate":
        climate(args.source, args.output)
    else:
        cover(args.source, args.output, args.bounds)


if __name__ == "__main__":
    main()

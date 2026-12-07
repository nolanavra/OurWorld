"""Build sparse quarter-degree elevation blocks from USGS 3DEP GeoTIFFs."""
import argparse
import gzip
import math
from pathlib import Path
import struct

import numpy as np
import rasterio
from rasterio.transform import from_bounds
from rasterio.warp import Resampling, reproject


def build_block(source, x, y, side, destination):
    step = 0.25 / side
    pad = step / 2
    west, south, east, north = x / 4, y / 4, (x + 1) / 4, (y + 1) / 4
    transform = from_bounds(west - pad, south - pad, east + pad, north + pad, side + 1, side + 1)
    samples = np.full((side + 1, side + 1), np.nan, dtype=np.float32)
    reproject(rasterio.band(source, 1), samples, dst_crs="EPSG:4326",
              dst_transform=transform, dst_nodata=np.nan, resampling=Resampling.bilinear)
    valid = np.isfinite(samples)
    if not valid.any():
        return
    origin = round(float(np.median(samples[valid])) * 10)
    values = np.full(samples.shape, -32768, dtype=np.int32)
    values[valid] = np.rint(samples[valid] * 10).astype(np.int32) - origin
    if np.any((values[valid] <= -32768) | (values[valid] > 32767)):
        raise ValueError(f"Elevation range exceeds the block format at {x}, {y}.")
    data = np.diff(values, axis=1, prepend=0).astype("<i2")
    output = struct.pack("<4sHi", b"EGE1", side, origin) + data.tobytes()
    (destination / f"{x}_{y}.gz").write_bytes(gzip.compress(output, compresslevel=6, mtime=0))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tiffs", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--bounds", nargs=4, type=float, required=True)
    parser.add_argument("--side", type=int, choices=(300, 450, 900), default=450)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    w, s, e, n = args.bounds
    by_tile = {}
    for x in range(math.floor(w * 4), math.ceil(e * 4)):
        for y in range(math.floor(s * 4), math.ceil(n * 4)):
            tile = f"n{y // 4 + 1:02}w{-x // 4 + int(x % 4 != 0):03}"
            by_tile.setdefault(tile, []).append((x, y))
    for tile, blocks in sorted(by_tile.items()):
        path = args.tiffs / f"{tile}.tif"
        if not path.is_file():
            print(f"Missing {tile}")
            continue
        with rasterio.open(path) as source:
            for x, y in blocks:
                build_block(source, x, y, args.side, args.output)
        print(f"{tile} {len(blocks)} blocks")


if __name__ == "__main__":
    main()

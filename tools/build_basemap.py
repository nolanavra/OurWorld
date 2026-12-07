"""Make the small runtime land/water/elevation raster from official source files."""
import argparse
from pathlib import Path
import struct
import zipfile

import numpy as np
import rasterio
from rasterio.features import rasterize
from rasterio.enums import Resampling
from rasterio.transform import from_bounds
import shapefile


def geometry(path):
    with zipfile.ZipFile(path) as source:
        shape = next(name for name in source.namelist() if name.endswith(".shp"))
        with source.open(shape) as stream, shapefile.Reader(shp=stream) as reader:
            yield from (feature.__geo_interface__ for feature in reader.iterShapes())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("land", "lakes", "elevation", "output"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    width, height = 1440, 720
    transform = from_bounds(-180, -90, 180, 90, width, height)
    water = rasterize(
        [(shape, 1) for shape in geometry(args.land)] +
        [(shape, 2) for shape in geometry(args.lakes)],
        out_shape=(height, width), transform=transform, dtype="uint8")
    with rasterio.open(args.elevation) as dem:
        if not np.allclose(tuple(dem.bounds), (-180, -90, 180, 90), atol=0.001):
            raise ValueError("Use a global ETOPO elevation GeoTIFF.")
        elevation = dem.read(1, out_shape=(height, width), resampling=Resampling.average)
    cells = np.empty(water.shape, dtype=[("surface", "u1"), ("elevation", "<i2")])
    cells["surface"] = water
    cells["elevation"] = np.rint(elevation).clip(-11000, 9000)
    args.output.write_bytes(struct.pack("<4sHH", b"EGB1", width, height) + cells.tobytes())


if __name__ == "__main__":
    main()

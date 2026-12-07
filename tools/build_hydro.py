"""Build a water-only supplement from USGS NHDWaterbody and a regional OSM pack."""
import argparse
import gzip
from pathlib import Path
import sqlite3
import struct
from tempfile import TemporaryDirectory

import pyogrio
from shapely import from_wkb, make_valid
from shapely.geometry import Polygon, box
from shapely.strtree import STRtree

from build_pack import Compiler, emit_pack


def osm_water(directory):
    seen = set()
    schema = (directory / "manifest.txt").read_text(encoding="utf-8").splitlines()[0]
    if schema not in {"EGP1", "EGP2", "EGP3", "EGP4", "EGP5", "EGP6"}:
        raise ValueError(f"Unsupported pack schema {schema}")
    for path in sorted(directory.glob("*.gz")):
        if path.name in {"roads.gz", "coverage.gz"} or (path.name.startswith("shared_") and not path.name.startswith("shared_2_")):
            continue
        data = gzip.decompress(path.read_bytes())
        if not data.startswith(b"EGF1"):
            raise ValueError(f"Invalid pack block {path}")
        offset = 4
        while offset < len(data):
            kind, identity, count = struct.unpack_from("<BqH", data, offset)
            offset += 11
            keep = kind == 2 and identity not in seen
            rings = []
            for _ in range(count):
                size, = struct.unpack_from("<I", data, offset)
                offset += 4
                end = offset + size * 8
                if keep:
                    rings.append([(x / 1e7, y / 1e7) for x, y in
                                  struct.iter_unpack("<ii", memoryview(data)[offset:end])])
                offset = end
            if kind == 1:
                offset += 3 if schema == "EGP6" else int(schema in {"EGP3", "EGP4", "EGP5"})
            if keep:
                seen.add(identity)
                yield make_valid(Polygon(rings[0], rings[1:]))


def polygon_parts(geometry):
    if geometry.geom_type == "Polygon":
        yield geometry
    elif hasattr(geometry, "geoms"):
        for part in geometry.geoms:
            yield from polygon_parts(part)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "osm_pack", "output"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--id", required=True)
    parser.add_argument("--snapshot", required=True)
    args = parser.parse_args()
    bounds = tuple(map(float, (args.osm_pack / "manifest.txt").read_text(encoding="utf-8").splitlines()[4].split(",")))
    clip = box(*bounds)
    osms = STRtree(list(osm_water(args.osm_pack)))
    meta, ids, geometries, _ = pyogrio.raw.read(args.source, layer="NHDWaterbody",
                                               bbox=bounds, where="FTYPE IN (390, 436)",
                                               return_fids=True, columns=["ftype"], force_2d=True)
    if meta["crs"] not in ("EPSG:4269", "EPSG:4326") and not meta["crs"].startswith(
            'COMPD_CS["NAD83 + NAVD88 height",GEOGCS["NAD83"'):
        raise ValueError("Convert NHDWaterbody to NAD83 or WGS84 first.")
    args.output.mkdir(parents=True, exist_ok=False)
    with TemporaryDirectory(dir=args.output.parent) as temp:
        db = sqlite3.connect(Path(temp) / "water.sqlite")
        try:
            db.executescript("CREATE TABLE features(data BLOB); CREATE TABLE chunks(x,y,feature); CREATE TABLE roads(data BLOB);")
            compiler = Compiler(db, bounds)
            count = 0
            for identity, raw in zip(ids, geometries):
                if raw is None:
                    continue
                geometry = make_valid(from_wkb(raw))
                for index, polygon in enumerate(polygon_parts(geometry.intersection(clip))):
                    if polygon.is_empty or any(polygon.intersection(osms.geometries[i]).area > 0
                                               for i in osms.query(polygon, predicate="intersects")):
                        continue
                    compiler.add(2, -(int(identity) * 65536 + index + 1), polygon,
                                 [polygon.exterior.coords, *(ring.coords for ring in polygon.interiors)])
                    count += 1
            emit_pack(db, args.output, args.id, args.snapshot,
                      "https://www.usgs.gov/national-hydrography/national-hydrography-dataset", bounds)
            print(f"{count} NHD polygons added", flush=True)
        finally:
            db.close()
    (args.output / "LICENSE.txt").write_text(
        "U.S. Geological Survey National Hydrography Dataset (NHDWaterbody).\n"
        "https://www.usgs.gov/national-hydrography/national-hydrography-dataset\n"
        "Clipped to the region and filtered against OpenStreetMap water outlines.\n", encoding="utf-8")


if __name__ == "__main__":
    main()

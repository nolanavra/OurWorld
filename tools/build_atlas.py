"""Build the lightweight global labels and highway layers from Natural Earth ZIPs."""
import argparse
import gzip
from pathlib import Path
import struct
import zipfile

import shapefile
from shapely.geometry import shape


def records(path):
    with zipfile.ZipFile(path) as archive:
        stem = next(name[:-4] for name in archive.namelist() if name.endswith(".shp"))
        with archive.open(stem + ".shp") as shp, archive.open(stem + ".dbf") as dbf:
            with shapefile.Reader(shp=shp, dbf=dbf) as reader:
                for row in reader.iterShapeRecords():
                    yield {key.lower(): value for key, value in row.record.as_dict().items()}, row.shape


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("roads", type=Path)
    for name in ("admin", "states", "regions", "marine", "lakes"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    highways = bytearray(b"EGH1")
    for row, line in records(args.roads):
        if row["type"] != "Major Highway" or row["scalerank"] > 4:
            continue
        simplified = shape(line.__geo_interface__).simplify(0.04)
        for part in getattr(simplified, "geoms", [simplified]):
            points = list(part.coords)
            highways.extend(struct.pack("<I", len(points)))
            for lon, lat in points:
                highways.extend(struct.pack("<ii", round(lon * 100000), round(lat * 100000)))
    (args.output / "highways.gz").write_bytes(gzip.compress(highways, mtime=0))

    labels = {}
    lake_prefix = {"Erie", "Ontario", "Superior", "Michigan", "Huron"}
    for source, kind, rank in ((args.admin, "land", 6), (args.states, "land", 4),
                               (args.regions, "land", 2), (args.marine, "sea", 2),
                               (args.lakes, "lake", 2)):
        for row, geom in records(source):
            name = row.get("name_en") or row.get("name")
            if not name or name == "-99" or row.get("scalerank", 0) > rank:
                continue
            if source == args.states and row.get("iso_a2") not in ("US", "CA", "AU") and row["scalerank"] > 2:
                continue
            if kind == "lake" and name in lake_prefix:
                name = "Lake " + name
            polygon = shape(geom.__geo_interface__)
            if polygon.is_empty:
                continue
            largest = max(getattr(polygon, "geoms", [polygon]), key=lambda part: part.area)
            point = largest.representative_point()
            size = min(160, max(9, polygon.area ** 0.5 * 3))
            key = (kind, name)
            if key not in labels or labels[key][2] < size:
                labels[key] = (point.x, point.y, size)
    with (args.output / "places.tsv").open("w", encoding="utf-8", newline="\n") as output:
        for (kind, name), (lon, lat, size) in sorted(labels.items(), key=lambda item: -item[1][2]):
            name = " ".join(name.split())
            output.write(f"{kind}\t{lon:.5f}\t{lat:.5f}\t{size:.1f}\t{name}\n")


if __name__ == "__main__":
    main()

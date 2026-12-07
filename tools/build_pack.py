"""Compile a pinned OSM PBF snapshot into an offline Earth GIS pack."""
import argparse
from collections import Counter
from contextlib import closing
from datetime import date
import gzip
import hashlib
import math
from pathlib import Path
import re
import os
import subprocess
import sys
import sqlite3
import struct
import tempfile

import osmium
from shapely import from_wkb, make_valid, prepare
from shapely.geometry import LineString, Point, Polygon, box
from shapely.ops import unary_union


STEP = 0.05
ATTRIBUTION = "© OpenStreetMap contributors"
STATES = Path(__file__).with_name("us-regions.txt").read_text(encoding="utf-8").split()
MAJOR = {"motorway", "trunk", "primary"}
ROADS = MAJOR | {"secondary", "tertiary", "residential", "unclassified",
                 "living_street", "service", "track"}


def point_kinds(tags):
    if tags.get("power") in {"pole", "tower"}:
        yield 6
    if tags.get("highway") == "street_lamp" and tags.get("support") not in {"ceiling", "wall", "wall_mounted", "wire"}:
        yield 13
    if tags.get("emergency") == "fire_hydrant" and tags.get("fire_hydrant:type") != "underground":
        yield 14


def pedestrian_kind(tags):
    if tags.get("highway") in {"footway", "path"}:
        return {"sidewalk": 9, "crossing": 15, "link": 15}.get(tags.get("footway"), 0)
    return 0


def encode(kind, identity, paths, use=None, finishes=None):
    body = bytearray(struct.pack("<BqH", kind, identity, len(paths)))
    for path in paths:
        body.extend(struct.pack("<I", len(path)))
        for lon, lat in path:
            body.extend(struct.pack("<ii", round(lon * 1e7), round(lat * 1e7)))
    if use is not None:
        body.append(use)
    if finishes is not None:
        body.extend(finishes)
    return bytes(body)


def building_finishes(tags):
    wall = {"wood": 1, "timber": 1, "log": 1, "wooden": 1, "brick": 2, "bricks": 2,
            "masonry": 2, "concrete": 3, "reinforced_concrete": 3, "concrete_block": 3,
            "stone": 4, "granite": 4, "limestone": 5, "sandstone": 6, "slate": 7,
            "marble": 8, "metal": 9, "steel": 9, "aluminium": 9, "aluminum": 9,
            "glass": 9}
    floor = {"wood": 1, "wooden": 1, "timber": 1, "hardwood": 1, "parquet": 1, "laminate": 1,
             "concrete": 2, "cement": 2, "tile": 3, "tiles": 3, "ceramic": 3, "terrazzo": 3,
             "stone": 4, "granite": 4, "limestone": 5, "sandstone": 6, "slate": 7,
             "marble": 8, "steel": 9, "metal": 9}

    def first_recognized(keys, choices):
        for key in keys:
            for token in (tags.get(key) or "").split(";"):
                value = choices.get(token.strip().lower())
                if value:
                    return value
        return 0

    return (first_recognized(("wall:material", "building:material", "building:facade:material", "material"), wall),
            first_recognized(("floor:material", "building:floor:material", "flooring", "indoor:surface"), floor))


def building_use(tags):
    categories = {
        "residential": 1, "house": 1, "detached": 1, "apartments": 1,
        "terrace": 1, "semidetached_house": 1, "bungalow": 1, "dormitory": 1,
        "commercial": 2, "retail": 2, "office": 2, "supermarket": 2,
        "industrial": 3, "warehouse": 3, "manufacture": 3, "factory": 3,
        "civic": 4, "public": 4, "school": 4, "hospital": 4, "church": 4,
        "university": 4, "kindergarten": 4, "fire_station": 4, "government": 4,
        "garage": 5, "garages": 5, "shed": 5, "carport": 5, "outbuilding": 5,
    }
    use = categories.get(tags.get("building:use"))
    if use:
        return use
    if tags.get("shop") not in {None, "", "no", "vacant"}:
        return 2
    amenity = tags.get("amenity")
    if amenity in {"restaurant", "cafe", "fast_food", "bar", "bank", "pub", "pharmacy"}:
        return 2
    if amenity in {"school", "hospital", "library", "townhall", "place_of_worship",
                   "community_centre", "police", "fire_station", "university", "kindergarten"}:
        return 4
    return categories.get(tags.get("building"), 0)


def write_records(path, records):
    with path.open("wb") as raw, gzip.GzipFile(filename="", fileobj=raw, mode="wb",
                                             compresslevel=6, mtime=0) as stream:
        stream.write(b"EGF1")
        for record in records:
            stream.write(record)
    with path.open("rb") as raw:
        return hashlib.file_digest(raw, "sha256").hexdigest()


def geometry_parts(geometry, kind):
    if geometry.is_empty:
        return
    if geometry.geom_type == kind:
        yield geometry
    else:
        for part in getattr(geometry, "geoms", ()):
            yield from geometry_parts(part, kind)


def read_coverage(path):
    """Read Osmosis .poly outlines and exclusion rings."""
    lines = iter(path.read_text(encoding="utf-8-sig").strip().splitlines())
    next(lines, None)
    included, excluded = [], []
    for line in lines:
        ring = line.strip()
        if ring == "END":
            break
        if not ring:
            continue
        points = []
        for line in lines:
            if line.strip() == "END":
                break
            lon, lat = (float(value) for value in line.split())
            if not (-180 <= lon <= 180 and -90 <= lat <= 90):
                raise ValueError("Coverage point is outside WGS84 bounds.")
            points.append((lon, lat))
        if len(points) < 3:
            raise ValueError("Coverage ring has fewer than three points.")
        (excluded if ring.startswith("!") else included).append(make_valid(Polygon(points)))
    if not included:
        raise ValueError("Coverage polygon has no included rings.")
    return unary_union(included).difference(unary_union(excluded))


def emit_pack(db, pack, identity, snapshot, source, bounds, schema="EGP1", coverage=None):
    """Offload large geometry shared by multiple chunks to a single compressed file."""
    manifest = [schema, identity, snapshot, source, ",".join(map(str, bounds))]
    if coverage is not None:
        name = "coverage.gz"
        digest = write_records(pack / name, (encode(2, i, [part.exterior.coords, *(r.coords for r in part.interiors)])
            for i, part in enumerate(geometry_parts(coverage, "Polygon"))))
        manifest.append(f"{name}\t{digest}")
    db.execute("CREATE TEMP TABLE shared (feature INTEGER PRIMARY KEY, reference BLOB)")
    db.execute("CREATE INDEX IF NOT EXISTS chunk_index ON chunks(x,y,feature)")
    for rowid, data in db.execute("""
        SELECT features.rowid, features.data FROM features
        JOIN (SELECT feature, COUNT(*) AS uses FROM chunks GROUP BY feature HAVING uses >= 4)
        AS repeated ON repeated.feature = features.rowid
        WHERE length(features.data) * repeated.uses >= 32768
    """):
        kind, osm_id = struct.unpack_from("<Bq", data)
        filename = f"shared_{kind}_{osm_id}.gz"
        digest = write_records(pack / filename, [data])
        manifest.append(f"{filename}\t{digest}")
        db.execute("INSERT INTO shared VALUES (?, ?)", (rowid, struct.pack("<BqH", kind | 128, osm_id, 0)))

    digest = write_records(pack / "roads.gz", (row[0] for row in db.execute("SELECT data FROM roads")))
    manifest.append(f"roads.gz\t{digest}")
    for x, y in db.execute("SELECT DISTINCT x,y FROM chunks ORDER BY x,y"):
        filename = f"{x}_{y}.gz"
        records = db.execute("""
            SELECT COALESCE(shared.reference, features.data)
            FROM chunks JOIN features ON features.rowid=chunks.feature
            LEFT JOIN shared ON shared.feature=chunks.feature
            WHERE x=? AND y=? ORDER BY chunks.feature
        """, (x, y))
        digest = write_records(pack / filename, (row[0] for row in records))
        manifest.append(f"{filename}\t{digest}")
    (pack / "manifest.txt").write_text("\n".join(manifest) + "\n", encoding="utf-8")
    (pack / "LICENSE.txt").write_text(
        f"{ATTRIBUTION}\nData source: {source}\n"
        "Open Data Commons Open Database License (ODbL) 1.0\n"
        "https://opendatacommons.org/licenses/odbl/1-0/\n"
        "https://www.openstreetmap.org/copyright\n", encoding="utf-8")


class Compiler(osmium.SimpleHandler):
    def __init__(self, db, bounds, coverage=None):
        super().__init__()
        self.db = db
        self.bounds = bounds
        self.extent = box(*bounds) if coverage is None else coverage
        self.coverage = coverage
        prepare(self.extent)
        self.counts = Counter()
        self.factory = osmium.geom.WKBFactory()

    def add(self, kind, identity, geom, paths, use=None, finishes=None):
        west, south, east, north = geom.bounds
        w, s, e, n = self.bounds
        if east < w or west > e or north < s or south > n:
            return
        if self.coverage is not None and not self.coverage.intersects(geom):
            return
        # Whole features in each intersecting chunk preserve walls at chunk seams.
        data = encode(kind, identity, paths, use, finishes)
        xs = range(math.floor(max(w, west) / STEP), math.floor(min(e, east) / STEP) + 1)
        ys = range(math.floor(max(s, south) / STEP), math.floor(min(n, north) / STEP) + 1)
        cursor = self.db.execute("INSERT INTO features(data) VALUES (?)", (data,))
        self.db.executemany("INSERT INTO chunks VALUES (?, ?, ?)",
                            ((x, y, cursor.lastrowid) for x in xs for y in ys))
        self.counts[f"kind_{kind}"] += 1

    def node(self, node):
        if not node.location.valid():
            return
        coords = (node.location.lon, node.location.lat)
        for kind in point_kinds(node.tags):
            self.add(kind, node.id, Point(coords), [[coords]])

    def way(self, way):
        highway = way.tags.get("highway", "")
        road = highway.removesuffix("_link")
        power = way.tags.get("power")
        sidewalk = pedestrian_kind(way.tags)
        if road not in ROADS and not sidewalk and power not in {"line", "minor_line"}:
            return
        if len(way.nodes) < 2 or not all(node.location.valid() for node in way.nodes):
            self.counts["incomplete_ways"] += 1
            return
        coords = [(node.location.lon, node.location.lat) for node in way.nodes]
        geom = LineString(coords)
        if geom.length == 0:
            self.counts["degenerate_ways"] += 1
            return
        if sidewalk:
            kind = sidewalk
        elif road == "service" and way.tags.get("service") == "driveway":
            kind = 12
        elif road in {"service", "track"}:
            kind = 10
        else:
            kind = 3 if road in MAJOR else 4 if road in ROADS else 5
        if kind != 5 and (way.tags.get("tunnel", "no") != "no" or way.tags.get("location") == "underground"):
            return
        self.add(kind, way.id, geom, [coords])
        w, s, e, n = self.bounds
        west, south, east, north = geom.bounds
        if highway in MAJOR and east >= w and west <= e and north >= s and south <= n:
            line = geom if self.extent.covers(geom) else geom.intersection(self.extent)
            paths = [part.simplify(0.001).coords for part in geometry_parts(line, "LineString") if part.length > 0]
            if paths:
                self.db.execute("INSERT INTO roads VALUES (?)", (encode(3, way.id, paths),))
                self.counts["world_roads"] += 1

    def area(self, area):
        tags = area.tags
        if tags.get("building", "no") != "no":
            kind = 1
        elif (tags.get("natural") == "water" or tags.get("waterway") == "riverbank"
              or tags.get("water") in {"pond", "lake", "reservoir"} or tags.get("landuse") == "reservoir"):
            kind = 2
        elif tags.get("amenity") == "parking" and tags.get("parking", "surface") in {"surface", "street_side", "layby"}:
            kind = 11
        else:
            return
        try:
            geom = from_wkb(self.factory.create_multipolygon(area))
        except (RuntimeError, ValueError):
            self.counts["incomplete_areas"] += 1
            return
        if not geom.is_valid:
            geom = make_valid(geom)
            self.counts["repaired_areas"] += 1
        for index, polygon in enumerate(geometry_parts(geom, "Polygon")):
            rings = [polygon.exterior.coords, *(ring.coords for ring in polygon.interiors)]
            self.add(kind, area.id * 65536 + index, polygon, rings,
                     building_use(tags) if kind == 1 else None,
                     building_finishes(tags) if kind == 1 else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pbf", type=Path)
    parser.add_argument("output", type=Path)
    ident = parser.add_mutually_exclusive_group(required=True)
    ident.add_argument("--id")
    ident.add_argument("--us-state", choices=STATES)
    parser.add_argument("--snapshot", type=date.fromisoformat)
    parser.add_argument("--source", required=True)
    parser.add_argument("--bounds", nargs=4, type=float,
                        metavar=("WEST", "SOUTH", "EAST", "NORTH"))
    parser.add_argument("--location-index", default="memory", choices=("memory", "disk"),
                        help="Store the OSM node-location index in RAM or in temporary disk space")
    parser.add_argument("--coverage-poly", type=Path, help="Exact extract boundary in Osmosis .poly format")
    args = parser.parse_args()
    if args.us_state:
        args.id = "us-" + args.us_state
    if args.bounds is None or args.snapshot is None:
        with osmium.io.Reader(args.pbf) as reader:
            header = reader.header()
            if args.bounds is None:
                header_box = header.box()
                if not header_box.valid():
                    parser.error("The extract has no bounding box. Specify --bounds.")
                args.bounds = [header_box.bottom_left.lon, header_box.bottom_left.lat,
                               header_box.top_right.lon, header_box.top_right.lat]
            if args.snapshot is None:
                timestamp = header.get("osmosis_replication_timestamp")
                if not timestamp:
                    parser.error("The extract has no snapshot timestamp. Specify --snapshot.")
                args.snapshot = date.fromisoformat(timestamp[:10])
    w, s, e, n = args.bounds
    if not (-180 <= w < e <= 180 and -90 <= s < n <= 90):
        parser.error("Invalid WGS84 bounds. Split a region at the antimeridian.")
    coverage = None
    if args.coverage_poly:
        try:
            coverage = read_coverage(args.coverage_poly).intersection(box(*args.bounds))
            if not list(geometry_parts(coverage, "Polygon")):
                raise ValueError("Coverage polygon does not overlap the requested bounds.")
            args.bounds = coverage.bounds
        except (OSError, ValueError) as error:
            parser.error(str(error))
    if not re.fullmatch(r"[a-z0-9][a-z0-9-]*", args.id) or any(c in args.source for c in "\r\n\t"):
        parser.error("Pack ID must be lowercase ASCII letters, digits or hyphens. Source must be one line.")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    if args.output.exists():
        parser.error("Output already exists.")
    worker_index = os.environ.get("EARTHGIS_DISK_INDEX_WORKER")
    if args.location_index == "disk" and os.name == "nt" and worker_index is None:
        # libosmium retains the mapped index handle until the Windows process exits.
        with tempfile.TemporaryDirectory(dir=args.output.parent) as index_directory:
            environment = dict(os.environ, EARTHGIS_DISK_INDEX_WORKER=str(Path(index_directory) / "nodes.idx"))
            result = subprocess.run([sys.executable, __file__, *sys.argv[1:]], env=environment)
        sys.exit(result.returncode)
    with tempfile.TemporaryDirectory(dir=args.output.parent) as scratch:
        directory = Path(scratch)
        pack = directory / "pack"
        pack.mkdir()
        with closing(sqlite3.connect(directory / "features.db")) as db:
            db.executescript("""
                PRAGMA journal_mode=OFF;
                PRAGMA temp_store=MEMORY;
                CREATE TABLE features (data BLOB);
                CREATE TABLE chunks (x INTEGER, y INTEGER, feature INTEGER);
                CREATE TABLE roads (data BLOB);
            """)
            relevant = osmium.filter.KeyFilter("building", "highway", "power", "natural", "waterway",
                                               "water", "landuse", "amenity", "emergency")
            compiler = Compiler(db, args.bounds, coverage)
            index_path = Path(worker_index) if worker_index else directory / 'nodes.idx'
            index = "flex_mem" if args.location_index == "memory" else f"sparse_file_array,{index_path}"
            compiler.apply_file(str(args.pbf), locations=True, idx=index, filters=[relevant])
            if not any(key.startswith("kind_") for key in compiler.counts):
                parser.error("No supported GIS features found inside the requested bounds.")
            db.commit()
            emit_pack(db, pack, args.id, args.snapshot.isoformat(), args.source, args.bounds,
                      schema="EGP6", coverage=coverage)
        pack.rename(args.output)
    print(f"{args.id} ({args.snapshot}, {args.location_index} index): " +
          ", ".join(f"{key}={count}" for key, count in sorted(compiler.counts.items())))


if __name__ == "__main__":
    main()

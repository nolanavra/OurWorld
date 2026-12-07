"""Download a U.S. Geofabrik extract and compile a local Earth GIS pack."""
import argparse
from datetime import date, timedelta
import hashlib
import math
from pathlib import Path
import subprocess
import sys
import tempfile
from urllib.error import HTTPError
from urllib.request import Request, urlopen
import venv


HERE = Path(__file__).resolve().parent
STATES = (HERE / "us-regions.txt").read_text(encoding="utf-8").split()
SERVER = "https://download.geofabrik.de/north-america/us"


def fetch(url, target):
    request = Request(url, headers={"User-Agent": "EarthGIS for RimWorld/1.7"})
    with urlopen(request, timeout=45) as source, target.open("wb") as out:
        total = int(source.headers.get("Content-Length") or 0)
        done = 0
        last = 0
        while data := source.read(1024 * 1024):
            out.write(data)
            done += len(data)
            if done - last >= 8 * 1024 * 1024:
                unit = 1024 * 1024
                size = f"{done / unit:.0f} / {total / unit:.0f} MiB" if total else f"{done / unit:.0f} MiB"
                print(f"Downloading {size}", flush=True)
                last = done
        if not done or (total and done != total):
            raise OSError("The download was incomplete.")


def fetch_extract(region, snapshot, target):
    base = f"{SERVER}/{region}/{region}"
    today = date.today()
    versions = [snapshot.strftime("%y%m%d")] if snapshot else [
        "latest", today.strftime("%y%m%d"), (today - timedelta(days=1)).strftime("%y%m%d")]
    for version in versions:
        url = f"{base}-{version}.osm.pbf"
        try:
            print(f"Downloading {region} ({version}) from Geofabrik", flush=True)
            fetch(url, target)
            return url
        except HTTPError as error:
            if error.code != 404:
                raise
    raise OSError("Geofabrik has no extract for that date. Try leaving the date blank or choose an available snapshot.")


def import_python(environment):
    executable = environment / ("Scripts/python.exe" if sys.platform == "win32" else "bin/python")
    if executable.exists():
        ready = subprocess.run([executable, "-c", "import osmium, shapely"],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if ready.returncode == 0:
            return executable
    print("Setting up Python GIS dependencies (first import)", flush=True)
    venv.EnvBuilder(with_pip=True).create(environment)
    subprocess.run([executable, "-m", "pip", "--disable-pip-version-check", "install",
                    "--only-binary=:all:", "osmium>=4.3,<5", "shapely>=2.1,<3"], check=True)
    return executable


def local_bounds(lat, lon, size):
    radius = size / (2 * 111.32)
    width = radius / math.cos(math.radians(lat))
    west, south, east, north = lon - width, lat - radius, lon + width, lat + radius
    if not (-180 <= west < east <= 180 and -90 < south < north < 90):
        raise ValueError("The local window crosses the antimeridian or a pole. Move its center or reduce its size.")
    return [f"{value:.7f}" for value in (west, south, east, north)]


def select_data_directory(preferred, fallback):
    failures = []
    for directory in dict.fromkeys(path for path in (preferred, fallback) if path is not None):
        try:
            packs = directory / "Packs"
            packs.mkdir(parents=True, exist_ok=True)
            with tempfile.TemporaryDirectory(prefix="write-test-", dir=directory) as scratch:
                probe = Path(scratch) / "probe"
                probe.write_bytes(b"OurWorld")
                with tempfile.TemporaryDirectory(prefix="write-test-", dir=packs) as staged:
                    target = Path(staged) / "probe"
                    probe.rename(target)
            return directory
        except OSError as error:
            failures.append(f"{directory}: {error.strerror or error}")
    raise OSError("No writable map storage folder. " + " | ".join(failures))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("region", choices=STATES)
    parser.add_argument("data_dir", type=Path)
    parser.add_argument("--fallback-data-dir", type=Path)
    parser.add_argument("--snapshot", type=date.fromisoformat)
    parser.add_argument("--local", nargs=3, type=float, metavar=("LATITUDE", "LONGITUDE", "WIDTH_KM"))
    args = parser.parse_args()
    bounds = []
    if args.local:
        lat, lon, size = args.local
        if not (-90 < lat < 90 and -180 <= lon <= 180 and 1 <= size <= 100):
            parser.error("Enter valid coordinates and a width of 1 to 100 km.")
        bounds = local_bounds(lat, lon, size)
    key = ",".join([args.snapshot.isoformat() if args.snapshot else "latest", *bounds])
    identity = f"download-us-{args.region}-{hashlib.sha256(key.encode()).hexdigest()[:12]}"
    data_dir = select_data_directory(args.data_dir, args.fallback_data_dir)
    print(f"Saving maps under {data_dir / 'Packs'}", flush=True)
    packs = data_dir / "Packs"
    destination = packs / identity
    if destination.exists():
        print("This area is already indexed. Choose different bounds or a dated snapshot to import another pack.", flush=True)
        return
    python = import_python(data_dir / "Importer")
    with tempfile.TemporaryDirectory(prefix="import-", dir=data_dir) as scratch:
        scratch = Path(scratch)
        pbf = scratch / "extract.osm.pbf"
        outline = scratch / "coverage.poly"
        source = fetch_extract(args.region, args.snapshot, pbf)
        fetch(f"{SERVER}/{args.region}/{args.region}.poly", outline)
        print("Indexing OSM features and writing local chunks", flush=True)
        command = [python, HERE / "build_pack.py", pbf, scratch / "pack", "--id", identity,
                   "--source", source, "--coverage-poly", outline, "--location-index", "disk"]
        if bounds:
            command.extend(["--bounds", *bounds])
        subprocess.run(command, check=True)
        (scratch / "pack").rename(destination)
    print(f"Pack installed in {destination}", flush=True)


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as exc:
        print(f"Import failed (tool exit {exc.returncode}). See the preceding messages.", file=sys.stderr, flush=True)
        sys.exit(1)
    except (OSError, ValueError) as exc:
        print(f"Import failed. {exc}", file=sys.stderr, flush=True)
        sys.exit(1)

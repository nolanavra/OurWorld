"""Compile the offline Earth faction catalog from Natural Earth and public company sites."""
import argparse
import gzip
from pathlib import Path
import xml.etree.ElementTree as ET

import numpy as np
import shapefile
from shapely import contains_xy, make_valid
from shapely.geometry import shape

POLITICAL = {
    "Usa": "United States", "Canada": "Canada", "CentralAmerica": "Mexico, Central America & Caribbean",
    "SouthAmerica": "South American Nations", "Eu": "European Union", "OtherEurope": "United Kingdom & Other Europe",
    "Russia": "Russia", "China": "China", "SouthAsia": "South Asia",
    "EastAsia": "East Asia", "SoutheastAsia": "Southeast Asia", "WestAsia": "West & Central Asia",
    "CentralAfrica": "Central African Nations", "OtherAfrica": "Other African Nations", "Oceania": "Oceania",
}
EU = set("AUT BEL BGR HRV CYP CZE DNK EST FIN FRA DEU GRC HUN IRL ITA LVA LTU LUX MLT NLD POL PRT ROU SVK SVN ESP SWE".split())
BALKANS = set("ALB BIH KOS MNE MKD SRB".split())
CENTRAL_AFRICA = set("BDI CMR CAF TCD COG COD GNQ GAB STP".split())
CITY_SOURCE = "https://www.naturalearthdata.com/downloads/10m-cultural-vectors/10m-populated-places/"
CORPORATE = {
    "Amazon": ("Amazon", "https://docs.aws.amazon.com/global-infrastructure/latest/regions/aws-regions.html", [
        ("Central Ohio", -83.001, 39.964, "cloud region"), ("São Paulo", -46.633, -23.550, "cloud region"),
        ("Cape Town", 18.424, -33.925, "cloud region"), ("Tokyo", 139.692, 35.690, "cloud region"),
        ("Frankfurt", 8.682, 50.111, "cloud region"), ("Mumbai", 72.878, 19.076, "cloud region"),
        ("Bahrain", 50.560, 26.187, "cloud region"), ("Melbourne", 144.963, -37.814, "cloud region"),
        ("Stockholm", 18.068, 59.329, "cloud region")]),
    "Microsoft": ("Microsoft", "https://learn.microsoft.com/en-us/azure/reliability/regions-list", [
        ("Johannesburg", 28.047, -26.204, "cloud region"), ("Dublin", -6.260, 53.350, "cloud region"),
        ("Sydney", 151.209, -33.868, "cloud region"), ("Redmond", -122.129, 47.674, "headquarters metro"),
        ("São Paulo", -46.633, -23.550, "cloud region"), ("Toronto", -79.383, 43.653, "cloud region"),
        ("Seoul", 126.978, 37.567, "cloud region"), ("Pune", 73.857, 18.520, "cloud region"),
        ("Dubai", 55.270, 25.205, "cloud region")]),
    "SpaceX": ("SpaceX", "https://www.spacex.com/launches/ispac", [
        ("Starbase", -97.157, 25.997, "launch region"), ("Cape Canaveral", -80.604, 28.405, "launch region"),
        ("Vandenberg", -120.520, 34.744, "launch region"), ("Hawthorne", -118.353, 33.916, "manufacturing metro"),
        ("McGregor", -97.409, 31.444, "development metro"), ("Memphis", -90.049, 35.149, "operations metro"),
        ("Bastrop", -97.315, 30.110, "manufacturing metro")]),
    "Samsung": ("Samsung Group", "https://semiconductor.samsung.com/about-us/global-network/", [
        ("Pyeongtaek", 127.113, 37.000, "manufacturing metro"), ("Austin", -97.743, 30.267, "manufacturing metro"),
        ("Suzhou", 120.585, 31.299, "manufacturing metro"), ("Hwaseong", 126.831, 37.199, "manufacturing metro"),
        ("Yokohama", 139.638, 35.444, "research metro"), ("Munich", 11.582, 48.135, "regional office")]),
    "Toyota": ("Toyota Group", "https://global.toyota/en/company/profile/facilities/manufacturing-worldwide/", [
        ("Toyota City", 137.156, 35.084, "manufacturing metro"), ("Derby", -1.475, 52.922, "manufacturing metro"),
        ("Sorocaba", -47.458, -23.501, "manufacturing metro"), ("Durban", 31.021, -29.857, "manufacturing metro"),
        ("Zárate", -59.030, -34.099, "manufacturing metro"), ("Samut Prakan", 100.596, 13.599, "manufacturing metro"),
        ("Valenciennes", 3.525, 50.358, "manufacturing metro"), ("Georgetown, Kentucky", -84.559, 38.210, "manufacturing metro"),
        ("Bengaluru", 77.595, 12.972, "manufacturing metro")]),
    "Tsmc": ("TSMC", "https://www.tsmc.com/english/aboutTSMC/TSMC_Fabs", [
        ("Hsinchu", 120.968, 24.804, "manufacturing metro"), ("Phoenix", -112.074, 33.449, "manufacturing metro"),
        ("Kumamoto", 130.708, 32.803, "manufacturing metro"), ("Nanjing", 118.797, 32.060, "manufacturing metro"),
        ("Shanghai", 121.474, 31.230, "manufacturing metro"), ("Camas", -122.399, 45.587, "manufacturing metro"),
        ("Tainan", 120.229, 23.000, "manufacturing metro")]),
    "Dhl": ("DHL Group", "https://www.dhl.com/de-en/microsites/express/hubs-hub/hub-leipzig/discover.html", [
        ("Leipzig", 12.373, 51.340, "logistics hub"), ("Cincinnati", -84.513, 39.103, "logistics hub"),
        ("Hong Kong", 114.169, 22.319, "logistics hub"), ("Singapore", 103.820, 1.352, "logistics hub"),
        ("Brussels", 4.484, 50.902, "logistics hub"), ("Dubai", 55.365, 25.253, "logistics hub"),
        ("Bahrain International", 50.638, 26.270, "logistics hub")]),
    "Siemens": ("Siemens", "https://cache.industry.siemens.com/dl/files/270/108969270/att_870569/v1/lrs_s7-1200.pdf", [
        ("Amberg", 11.863, 49.445, "manufacturing metro"), ("Chengdu", 104.066, 30.573, "manufacturing metro"),
        ("Kalwa", 72.998, 19.197, "manufacturing metro"), ("Munich", 11.582, 48.135, "headquarters metro"),
        ("Erlangen", 11.005, 49.589, "development metro"), ("Sacramento", -121.494, 38.582, "manufacturing metro")]),
    "Airbus": ("Airbus", "https://www.airbus.com/en/products-services/commercial-aircraft/passenger-aircraft", [
        ("Toulouse", 1.444, 43.604, "assembly metro"), ("Hamburg", 9.994, 53.551, "assembly metro"),
        ("Mobile", -88.040, 30.695, "assembly metro"), ("Tianjin", 117.200, 39.085, "assembly metro"),
        ("Mirabel", -74.032, 45.650, "assembly metro"), ("Broughton", -2.996, 53.167, "manufacturing metro"),
        ("Getafe", -3.733, 40.305, "manufacturing metro"), ("Nantes", -1.553, 47.218, "manufacturing metro")]),
    "Tata": ("Tata Group", "https://www.tatasteel.com/investors/integrated-report-2025-26/corporate-portrait.html", [
        ("Jamshedpur", 86.202, 22.804, "steel works region"), ("Kalinganagar", 86.015, 20.940, "steel works region"),
        ("IJmuiden", 4.619, 52.459, "steel works region"), ("Port Talbot", -3.780, 51.593, "steel works region"),
        ("Meramandali", 85.263, 20.756, "steel works region"), ("Ludhiana", 75.857, 30.901, "steel works region"),
        ("Rayong", 101.281, 12.681, "steel works region")]),
    "Alphabet": ("Alphabet", "https://docs.cloud.google.com/infrastructure-manager/docs/locations", [
        ("Columbus", -82.999, 39.961, "Google Cloud metro"), ("Querétaro", -100.389, 20.588, "Google Cloud metro"),
        ("Montréal", -73.567, 45.502, "Google Cloud metro"), ("Council Bluffs", -95.860, 41.262, "Google Cloud metro"),
        ("Santiago", -70.669, -33.449, "Google Cloud metro"), ("São Paulo", -46.633, -23.550, "Google Cloud metro"),
        ("Johannesburg", 28.047, -26.204, "Google Cloud metro"), ("Doha", 51.531, 25.285, "Google Cloud metro"),
        ("Dammam", 50.102, 26.421, "Google Cloud metro"), ("Madrid", -3.704, 40.417, "Google Cloud metro"),
        ("Warsaw", 21.012, 52.230, "Google Cloud metro"), ("Stockholm", 18.068, 59.329, "Google Cloud metro"),
        ("Eemshaven", 6.839, 53.444, "Google Cloud metro"), ("Jakarta", 106.846, -6.209, "Google Cloud metro"),
        ("Osaka", 135.502, 34.694, "Google Cloud metro"), ("Sydney", 151.209, -33.868, "Google Cloud metro"),
        ("Melbourne", 144.963, -37.814, "Google Cloud metro")]),
    "DpWorld": ("DP World Group", "https://www.dpworld.com/en/ports-terminals", [
        ("Luanda", 13.234, -8.839, "port metro"), ("Dakar", -17.447, 14.693, "port metro"),
        ("Dar es Salaam", 39.208, -6.817, "port metro"), ("Berbera", 45.014, 10.440, "port metro"),
        ("Sokhna", 32.320, 29.602, "port metro"), ("Callao", -77.119, -12.056, "port metro"),
        ("Santos", -46.333, -23.960, "port metro"), ("San Antonio, Chile", -71.615, -33.593, "port metro"),
        ("Buenos Aires", -58.382, -34.603, "port metro"), ("Paramaribo", -55.170, 5.852, "port metro"),
        ("Caucedo", -69.624, 18.429, "port metro"), ("Vancouver", -123.121, 49.283, "port metro"),
        ("Prince Rupert", -130.320, 54.315, "port metro"), ("Antwerp", 4.403, 51.220, "port metro"),
        ("Constanța", 28.635, 44.177, "port metro"), ("Southampton", -1.405, 50.910, "port metro"),
        ("Jeddah", 39.172, 21.490, "port metro"), ("Jebel Ali", 55.059, 24.985, "port metro"),
        ("Karachi", 67.010, 24.860, "port metro"), ("Surabaya", 112.752, -7.249, "port metro"),
        ("Brisbane", 153.026, -27.469, "port metro"), ("Fremantle", 115.747, -32.056, "port metro")]),
    "Accor": ("Accor Group", "https://all.accor.com/a/en/destination/continent/hotels-africa-c06.html", [
        ("Accra", -0.187, 5.604, "hospitality metro"), ("Abidjan", -4.024, 5.348, "hospitality metro"),
        ("Nairobi", 36.822, -1.292, "hospitality metro"), ("Kigali", 30.059, -1.949, "hospitality metro"),
        ("Casablanca", -7.590, 33.573, "hospitality metro"), ("Luxor", 32.640, 25.687, "hospitality metro"),
        ("Queenstown", 168.659, -45.031, "hospitality metro"), ("Wellington", 174.776, -41.287, "hospitality metro"),
        ("Nadi", 177.416, -17.776, "hospitality metro"), ("Suva", 178.441, -18.125, "hospitality metro"),
        ("Darwin", 130.845, -12.464, "hospitality metro"), ("Cairns", 145.770, -16.922, "hospitality metro"),
        ("Hobart", 147.327, -42.882, "hospitality metro"), ("Adelaide", 138.601, -34.929, "hospitality metro"),
        ("Auckland", 174.763, -36.849, "hospitality metro"), ("Bogotá", -74.072, 4.711, "hospitality metro"),
        ("Montevideo", -56.165, -34.901, "hospitality metro"), ("Belém", -48.490, -1.455, "hospitality metro"),
        ("Quito", -78.468, -0.184, "hospitality metro"), ("Rio de Janeiro", -43.173, -22.907, "hospitality metro"),
        ("Canberra", 149.130, -35.281, "hospitality metro"), ("Newcastle", 151.779, -32.927, "hospitality metro")]),
    "Leidos": ("Leidos", "https://www.leidos.com/markets/government/antarctic-support-contract", [
        ("McMurdo Station", 166.6683, -77.8480, "Antarctic research support"),
        ("Palmer Station", -64.0512, -64.7750, "Antarctic research support"),
        ("Amundsen–Scott South Pole Station", 0.0, -90.0, "Antarctic research support")]),
}
SOURCE_OVERRIDES = {
    **{("Accor", site): "https://all.accor.com/a/en/experiences/australian-airport-hotels.html"
       for site in ("Darwin", "Cairns", "Hobart", "Adelaide")},
    ("Accor", "Quito"): "https://all.accor.com/a/en/destination/city/hotels-quito-v6842.html",
    ("Accor", "Rio de Janeiro"): "https://all.accor.com/a/en/destination/city/hotels-rio-de-janeiro-v6871.html",
    ("Accor", "Canberra"): "https://all.accor.com/a/en/destination/continent/hotels-australia-pacific-c05.html",
    ("Accor", "Newcastle"): "https://all.accor.com/a/en/experiences/australian-airport-hotels.html",
    ("Accor", "Auckland"): "https://all.accor.com/a/en/destination/country/hotels-new-zealand-pnz.html",
    **{("Accor", site): "https://all.accor.com/a/en/destination/continent/hotels-south-america-c02.html"
       for site in ("Bogotá", "Montevideo", "Belém")},
    ("Accor", "Accra"): "https://all.accor.com/a/en/destination/city/hotels-accra-v4674.html",
    ("Accor", "Queenstown"): "https://all.accor.com/a/en/destination/city/hotels-queenstown-v7416.html",
    ("Accor", "Wellington"): "https://all.accor.com/a/en/destination/city/hotels-wellington-v5704.html",
    **{("Accor", site): "https://all.accor.com/a/en/destination/country/hotels-fiji-islands-pa1.html" for site in ("Nadi", "Suva")},
    ("Amazon", "Central Ohio"): "https://assets.aboutamazon.com/9c/1f/d6832f10415db61093f00de56824/awsohioeisfactsheetmarch2024.pdf",
    ("Microsoft", "Redmond"): "https://news.microsoft.com/visit-us/",
    ("Dhl", "Singapore"): "https://www.dhl.com/sg-en/home/press/press-archive/2026/dhl-group-strengthens-its-life-sciences-and-healthcare-capabilities-in-singapore.html",
    **{("SpaceX", site): "https://new.spacex.com/mission" for site in ("Hawthorne", "McGregor")},
    **{("SpaceX", site): "https://content.spacex.com/cms-assets/FINAL_Documents%20and%20Updates/SpaceX%20-%20EU%20Prospectus%20%28Approved%20by%20Bafin%29%20-%20June%205%2C%202026.pdf" for site in ("Memphis", "Bastrop")},
    **{("Dhl", site): "https://www.dhl.com/global-en/microsites/express/hubs-hub.html" for site in ("Brussels", "Dubai", "Bahrain International")},
    **{("Siemens", site): "https://www.siemens.com/de-de/company/global-locations/" for site in ("Munich", "Erlangen", "Sacramento")},
    **{("Airbus", site): "https://www.airbus.com/en/products-services/commercial-aircraft/the-life-cycle-of-an-aircraft/production" for site in ("Broughton", "Getafe", "Nantes")},
}
SOURCE_OVERRIDES[("Siemens", "Sacramento")] = "https://www.mobility.siemens.com/us/en/company/locations.html"
SOURCE_OVERRIDES[("Airbus", "Broughton")] = "https://www.airbus.com/en/newsroom/press-releases/2026-09-airbus-invests-into-uk-manufacturing-to-support-global-production-ramp-up"


def region(country, info):
    if country in EU:
        return "Eu"
    if country in BALKANS:
        return "OtherEurope"
    if country in CENTRAL_AFRICA:
        return "CentralAfrica"
    special = {"USA": "Usa", "CAN": "Canada", "RUS": "Russia", "CHN": "China"}
    if country in special:
        return special[country]
    continent, subregion = info
    if continent in {"North America", "South America", "Europe", "Africa", "Oceania"}:
        return {"North America": "CentralAmerica", "South America": "SouthAmerica", "Europe": "OtherEurope",
                "Africa": "OtherAfrica", "Oceania": "Oceania"}[continent]
    return {"Southern Asia": "SouthAsia", "Eastern Asia": "EastAsia", "South-Eastern Asia": "SoutheastAsia",
            "Western Asia": "WestAsia", "Central Asia": "WestAsia"}.get(subregion)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("countries", "cities", "mod"):
        parser.add_argument(arg, type=Path)
    args = parser.parse_args()
    codes = {key: i + 1 for i, key in enumerate(POLITICAL)}
    regions = {}
    grid = np.zeros((720, 1440), dtype=np.uint8)
    with shapefile.Reader(str(args.countries), encoding="utf-8") as countries:
        for item in countries.iterShapeRecords():
            row = item.record
            bloc = region(row.ADM0_A3, (row.CONTINENT, row.SUBREGION))
            regions[row.ADM0_A3] = bloc
            if not bloc or item.shape.shapeType == 0:
                continue
            polygon = make_valid(shape(item.shape.__geo_interface__))
            for part in getattr(polygon, "geoms", [polygon]):
                if part.is_empty or part.geom_type != "Polygon":
                    continue
                west, south, east, north = part.bounds
                x = np.arange(max(0, int((west + 180) * 4)), min(1440, int((east + 180) * 4) + 1))
                y = np.arange(max(0, int((south + 90) * 4)), min(720, int((north + 90) * 4) + 1))
                if not len(x) or not len(y):
                    continue
                matches = contains_xy(part, (x[None, :] + .5) / 4 - 180, (y[:, None] + .5) / 4 - 90)
                window = grid[np.ix_(y, x)]
                window[matches] = codes[bloc]
                grid[np.ix_(y, x)] = window

    with shapefile.Reader(str(args.cities), encoding="utf-8") as cities:
        places = sorted((r for r in cities.iterRecords() if r.POP_MAX > 0),
                        key=lambda r: (-r.POP_MAX, r.NAMEASCII, r.NE_ID))
    catalog = []
    for faction, label in POLITICAL.items():
        candidates = [r for r in places if regions.get(r.ADM0_A3) == faction
                      and r.FEATURECLA not in {"Historic place", "Scientific station"}]
        if len(candidates) < 8:
            raise ValueError(f"{label} only has {len(candidates)} cities")
        catalog.extend((1, faction, i, r.NAME_EN or r.NAME, r.LONGITUDE, r.LATITUDE, codes[faction],
                        "city", CITY_SOURCE, "")
                       for i, r in enumerate(candidates))

    def land_region(lon, lat):
        x, y = int((lon + 180) * 4) % 1440, min(719, int((lat + 90) * 4))
        # Coastal industrial sites can be on a water pixel in the coarse region raster.
        for radius in range(4):
            offsets = sorted(((dx, dy) for dx in range(-radius, radius + 1)
                              for dy in range(-radius, radius + 1)),
                             key=lambda offset: offset[0] ** 2 + offset[1] ** 2)
            for dx, dy in offsets:
                code = grid[max(0, min(719, y + dy)), (x + dx) % 1440]
                if code:
                    return int(code)
        raise ValueError(f"No continental region near {lat}, {lon}")

    zone_by_bloc = {
        "Usa": "North America", "Canada": "North America", "CentralAmerica": "North America",
        "SouthAmerica": "South America", "Eu": "Europe", "OtherEurope": "Europe",
        "CentralAfrica": "Africa", "OtherAfrica": "Africa", "Oceania": "Oceania",
    }
    names_by_code = {code: name for name, code in codes.items()}
    for faction, (_, source, picks) in CORPORATE.items():
        for i, (name, lon, lat, kind) in enumerate(picks):
            code = 0 if lat <= -60 else land_region(lon, lat)
            bloc = names_by_code.get(code)
            zone = "Antarctica" if not code else zone_by_bloc.get(bloc, "Asia")
            if bloc == "Russia" and lon < 60:
                zone = "Europe"
            catalog.append((2, faction, i, name, lon, lat, code, kind,
                            SOURCE_OVERRIDES.get((faction, name), source), zone))

    data = args.mod / "Data"
    (data / "faction-sites.tsv").write_text("\n".join("\t".join(map(str, row)) for row in catalog) + "\n", encoding="utf-8")
    (data / "faction-regions.gz").write_bytes(gzip.compress(grid.tobytes(), mtime=0))
    xml = ET.Element("Defs")
    names = dict(POLITICAL, **{key: value[0] for key, value in CORPORATE.items()})
    colors = ["(0.27,0.53,0.88)", "(0.79,0.31,0.34)", "(0.21,0.68,0.56)", "(0.78,0.60,0.22)", "(0.65,0.43,0.85)"]
    icons = ["Town", "TownRough", "Village", "VillageRough", "VillageSavage", "PirateOutpost"]
    for index, (key, label) in enumerate(names.items()):
        node = ET.SubElement(xml, "FactionDef", ParentName="OutlanderFactionBase")
        icon = "World/WorldObjects/Expanding/" + icons[index % len(icons)]
        for field, value in {
            "defName": "EarthGIS_" + key, "label": label, "fixedName": label,
            "description": f"{label} as a fictional OurWorld faction. Starting standings are assigned by the world seed.",
            "requiredCountAtGameStart": "0", "maxConfigurableAtWorldCreation": "0",
            "settlementGenerationWeight": "0", "colorSpectrum": colors[index % len(colors)],
            "factionIconPath": icon, "settlementTexturePath": icon,
        }.items():
            if field == "colorSpectrum":
                ET.SubElement(ET.SubElement(node, field, Inherit="False"), "li").text = value
            else:
                ET.SubElement(node, field).text = value
    tree = ET.ElementTree(xml)
    ET.indent(tree, space="  ")
    tree.write(args.mod / "Defs" / "EarthFactions.xml", encoding="utf-8", xml_declaration=True)
    print(f"Compiled {len(catalog)} faction sites.")


if __name__ == "__main__":
    main()

"""Build the offline China place index used by DeskCanvas city/region search.

Source dataset: xiangyuecn/AreaCity-JsSpider-StatsGov (MIT), release
2025.251231.260403 (省市区三级区划 + 高德 GCJ-02 中心坐标).
Requires: pip install py7zr

Usage (from repo root):
    python scripts/build-china-place-index.py [--local-dir <dir-with-extracted-csv>]
Output:
    src/DeskCanvas.Runtime/Resources/china-places.json
"""

from __future__ import annotations

import argparse
import csv
import json
import math
import os
import subprocess
import tempfile
import urllib.request
import zipfile
import io

RELEASE = "2025.251231.260403"
URLS = [
    "https://github.com/xiangyuecn/AreaCity-JsSpider-StatsGov/releases/download/{tag}/ok_data_level3-4.csv.7z",
    "https://github.com/xiangyuecn/AreaCity-JsSpider-StatsGov/releases/download/{tag}/ok_geo.csv.7z",
    "https://gitee.com/xiangyuecn/AreaCity-JsSpider-StatsGov/releases/download/{tag}/ok_data_level3-4.csv.7z",
    "https://gitee.com/xiangyuecn/AreaCity-JsSpider-StatsGov/releases/download/{tag}/ok_geo.csv.7z",
]
REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUTPUT = os.path.join(REPO_ROOT, "src", "DeskCanvas.Runtime", "Resources", "china-places.json")

PI = math.pi
A = 6378245.0
EE = 0.00669342162296594323


def _transform_lat(x: float, y: float) -> float:
    ret = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * math.sqrt(abs(x))
    ret += (20.0 * math.sin(6.0 * x * PI) + 20.0 * math.sin(2.0 * x * PI)) * 2.0 / 3.0
    ret += (20.0 * math.sin(y * PI) + 40.0 * math.sin(y / 3.0 * PI)) * 2.0 / 3.0
    ret += (160.0 * math.sin(y / 12.0 * PI) + 320 * math.sin(y * PI / 30.0)) * 2.0 / 3.0
    return ret


def _transform_lon(x: float, y: float) -> float:
    ret = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * math.sqrt(abs(x))
    ret += (20.0 * math.sin(6.0 * x * PI) + 20.0 * math.sin(2.0 * x * PI)) * 2.0 / 3.0
    ret += (20.0 * math.sin(x * PI) + 40.0 * math.sin(x / 3.0 * PI)) * 2.0 / 3.0
    ret += (150.0 * math.sin(x / 12.0 * PI) + 300.0 * math.sin(x / 30.0 * PI)) * 2.0 / 3.0
    return ret


def gcj02_to_wgs84(lon: float, lat: float) -> tuple[float, float]:
    """Approximate inverse of the GCJ-02 offset (sub-metre in practice)."""
    if not (73.66 < lon < 135.05 and 3.86 < lat < 53.55):
        return lon, lat
    dlat = _transform_lat(lon - 105.0, lat - 35.0)
    dlon = _transform_lon(lon - 105.0, lat - 35.0)
    radlat = lat / 180.0 * PI
    magic = math.sin(radlat)
    magic = 1 - EE * magic * magic
    sqrtmagic = math.sqrt(magic)
    dlat = (dlat * 180.0) / ((A * (1 - EE)) / (magic * sqrtmagic) * PI)
    dlon = (dlon * 180.0) / (A / sqrtmagic * math.cos(radlat) * PI)
    return lon * 2 - (lon + dlon), lat * 2 - (lat + dlat)


def ensure_csvs(local_dir: str) -> tuple[str, str]:
    data_csv = os.path.join(local_dir, "ok_data_level3.csv")
    geo_csv = os.path.join(local_dir, "ok_geo.csv")
    if os.path.exists(data_csv) and os.path.exists(geo_csv):
        return data_csv, geo_csv
    try:
        import py7zr  # noqa: F401
    except ImportError as exc:  # pragma: no cover
        raise SystemExit("py7zr is required: python -m pip install py7zr") from exc

    for url_tpl in URLS:
        url = url_tpl.format(tag=RELEASE)
        archive = os.path.join(local_dir, os.path.basename(url))
        if not os.path.exists(archive):
            print("downloading", url)
            try:
                urllib.request.urlretrieve(url, archive)
            except Exception as exc:  # try the next mirror
                print("  failed:", exc)
                if os.path.exists(archive):
                    os.remove(archive)
                continue
        import py7zr

        with py7zr.SevenZipFile(archive, "r") as z:
            z.extractall(local_dir)
        if os.path.exists(data_csv) and os.path.exists(geo_csv):
            return data_csv, geo_csv
    raise SystemExit("could not obtain ok_data_level3.csv / ok_geo.csv")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--local-dir", default=os.path.join(tempfile.gettempdir(), "areacity"))
    args = parser.parse_args()
    os.makedirs(args.local_dir, exist_ok=True)
    data_csv, geo_csv = ensure_csvs(args.local_dir)

    csv.field_size_limit(10**9)
    with open(data_csv, encoding="utf-8-sig", newline="") as f:
        rows = list(csv.DictReader(f))
    by_id = {r["id"]: r for r in rows}

    geo: dict[str, str] = {}
    with open(geo_csv, encoding="utf-8-sig", newline="") as f:
        rd = csv.reader(f)
        next(rd)
        for row in rd:
            if len(row) >= 6 and row[5] and row[5] != "EMPTY":
                geo[row[0]] = row[5]

    places = []
    skipped_no_geo = 0
    skipped_dummy = 0
    for r in rows:
        deep = int(r["deep"])
        if deep not in (1, 2):
            continue
        parent = by_id.get(r["pid"])
        if deep == 2 and parent is not None and parent["name"] == r["name"]:
            skipped_dummy += 1  # filler district for 直筒子市 / 港澳 etc.
            continue
        point = geo.get(r["id"])
        if not point:
            skipped_no_geo += 1
            continue
        lng_s, lat_s = point.split()
        lng, lat = gcj02_to_wgs84(float(lng_s), float(lat_s))

        if deep == 1:
            province = parent["ext_name"] if parent else r["ext_name"]
            city = r["ext_name"]
        else:
            city_row = parent
            province_row = by_id.get(city_row["pid"]) if city_row else None
            province = province_row["ext_name"] if province_row else ""
            city = city_row["ext_name"] if city_row else ""

        ext_id = r["ext_id"]
        adcode = ext_id[:6] if len(ext_id) >= 6 and ext_id[:6].isdigit() and ext_id[:6] != "000000" else ""
        places.append([
            r["ext_name"],                  # 0 full name (郫都区 / 成都市)
            r["name"],                      # 1 short name (郫都 / 成都)
            r["pinyin"].replace(" ", "").lower(),  # 2 pinyin (pidu / chengdu)
            province,                       # 3 province full name
            city,                           # 4 city full name
            adcode,                         # 5 adcode (510117)
            deep,                           # 6 level: 1 city, 2 district
            round(lng, 5),                  # 7 WGS-84 longitude
            round(lat, 5),                  # 8 WGS-84 latitude
        ])

    places.sort(key=lambda p: (p[5] or "999999", p[6], p[0]))
    payload = {
        "version": 1,
        "source": f"AreaCity-JsSpider-StatsGov {RELEASE} (MIT); coords GCJ-02 converted to WGS-84",
        "fields": ["name", "shortName", "pinyin", "province", "city", "adcode", "level", "lon", "lat"],
        "places": places,
    }
    os.makedirs(os.path.dirname(OUTPUT), exist_ok=True)
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        json.dump(payload, f, ensure_ascii=False, separators=(",", ":"))
    print(f"wrote {OUTPUT}: {len(places)} places, {os.path.getsize(OUTPUT)} bytes")
    print(f"skipped: no-geo={skipped_no_geo}, filler-district={skipped_dummy}")
    pidu = [p for p in places if p[1] == "郫都"]
    print("sample:", pidu)


if __name__ == "__main__":
    main()

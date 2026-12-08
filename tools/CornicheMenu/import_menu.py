"""Preview: python import_menu.py. Apply: python import_menu.py --apply (admin token prompted)."""
import argparse
from collections import defaultdict
from getpass import getpass
import json
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request, urlopen

BASE = "https://mosnadfoodapi.runasp.net/api/v1/"


def prepare(menu):
    for category in menu["categories"]:
        prices = defaultdict(dict)
        for item in category["items"]:
            if not item["name"] or item["price"] <= 0:
                raise ValueError(item)
            prices[item["name"]][item["price"]] = None
        for name, variants in prices.items():
            for price in variants:
                label = name if len(variants) == 1 else f"{name} ({price} ر.ي)"
                yield category["name"], label, price


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true")
    args = parser.parse_args()
    menu = json.loads(Path(__file__).with_name("menu.json").read_text(encoding="utf-8"))
    rows = list(prepare(menu))
    print(f'{len(menu["categories"])} categories, {len(rows)} distinct menu entries')
    if not args.apply:
        return

    token = getpass("Admin access token: ").strip()
    if not token:
        raise SystemExit("Admin access token required")

    def api(path, payload=None):
        body = None if payload is None else json.dumps(payload).encode("utf-8")
        request = Request(BASE + path, data=body, headers={
            "Authorization": f"Bearer {token}", "Content-Type": "application/json"})
        try:
            with urlopen(request, timeout=25) as response:
                return json.load(response)
        except HTTPError as error:
            raise SystemExit(f"{path}: HTTP {error.code}: {error.read().decode(errors='replace')}") from error

    categories = {c["name"]: c for c in api("food-categories?includeInactive=true")}
    existing = {}
    page = 1
    while True:
        result = api(f"food-items?includeArchived=true&pageSize=100&page={page}")
        for item in result["items"]:
            existing[item["foodCategoryId"], item["name"]] = item
        if page >= result["totalPages"]:
            break
        page += 1
    added = skipped = 0
    for group, name, price in rows:
        if group not in categories:
            categories[group] = api("food-categories", {"name": group})
        category = categories[group]
        if not category["isActive"]:
            raise SystemExit(f"Review inactive category: {group}")
        key = category["id"], name
        if key in existing:
            item = existing[key]
            if item["price"] != price or item["isArchived"] or not item["isAvailable"]:
                print(f"Existing item differs; preserved: {group} / {name}")
            skipped += 1
            continue
        existing[key] = api("food-items", {"foodCategoryId": key[0], "name": name,
                            "price": price, "unit": menu["unit"], "isAvailable": True})
        added += 1
    print(f"Created {added}, already present {skipped}")


if __name__ == "__main__":
    main()

"""Join full game resource names to true product icons (never numeric guesses).

MstAccessory.Resource.PrefabName -> m_acce{PrefabName}_{character}[_{hair}].prefab.
The filename suffix/fallback forms are from AssembleCharacter.ParseAccessoryFileName;
both the complete master resource name and character must match. Hair attachments
keep the parent hairstyle icon and are explicitly labelled as such by the UI.
"""
import argparse
import collections
import csv
import json
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parents[1]
COLUMNS = ["prefab_name", "prefab_bundle", "character_id", "product_type", "product_id",
           "accessory_type", "resource_id", "icon_name", "icon_bundle", "source"]


def catalog_index(path):
    prefabs, icons = {}, collections.defaultdict(set)
    with path.open(encoding="utf-8-sig") as handle:
        for line in handle:
            cells = line.rstrip("\n\r").split("\t")
            if len(cells) != 3:
                continue
            kind, name, bundle = cells
            if kind == "AssetBundle" and name.lower().endswith(".prefab"):
                name = name.replace("\\", "/").rsplit("/", 1)[-1].lower()
                if name.startswith("m_acce_"):
                    prefabs[name] = bundle
            elif kind == "Sprite" and re.fullmatch(r"product_icon_(25|26)_\d{7,}", name, re.I):
                icons[name.lower()].add(bundle)
    return prefabs, icons


def build_rows(master, prefabs, icons):
    # Index the exact entire resource stem plus the character, not just its ID.
    by_resource = collections.defaultdict(list)
    for name, bundle in sorted(prefabs.items()):
        match = re.fullmatch(r"m_acce(?P<resource>_.+)_(?P<char>\d{2})(?:_\d{3})?\.prefab", name)
        if match:
            by_resource[(match["resource"], int(match["char"]))].append((name, bundle))
    output, misses = {}, collections.Counter()
    for item in sorted(master, key=lambda item: (0 if item["product_type"] == "26" else 1,
                                                 0 if item["costume_type"] == "1" else 1,
                                                 int(item["product_id"]))):
        if item["source"] not in ("game_master_accessory", "game_master_hairstyle_attachment"):
            raise ValueError("Unverified master source")
        character = int(item["character_id"])
        resource = item["resource_prefab"].lower()
        icon = item["icon_name"].lower()
        expected = f"product_icon_{int(item['product_type']):02d}_{int(item['product_id']):07d}"
        if icon != expected or not resource.startswith("_"):
            raise ValueError(f"Invalid master resource/icon: {item}")
        bundles = icons.get(icon, set())
        if len(bundles) != 1:
            misses["missing_or_ambiguous_icon"] += 1
            continue
        matches = by_resource.get((resource, character), []) + by_resource.get((resource, 0), [])
        if not matches:
            misses["no_exact_prefab"] += 1
        for name, bundle in matches:
            key = (name, character)
            # Several products can reuse the same mesh. Keep a stable, real
            # product; a direct accessory icon outranks a parent hairstyle icon.
            if key not in output:
                output[key] = dict(prefab_name=name, prefab_bundle=bundle, character_id=str(character),
                    product_type=item["product_type"], product_id=item["product_id"],
                    accessory_type=item["accessory_type"], resource_id=item["resource_id"],
                    icon_name=icon, icon_bundle=next(iter(bundles)), source=item["source"])
    return sorted(output.values(), key=lambda row: (row["prefab_name"], int(row["character_id"]))), misses


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=pathlib.Path, default=ROOT / "Assets/StreamingAssets/PrismData/asset_catalog.txt")
    parser.add_argument("--master", type=pathlib.Path, default=ROOT / "reverse_out/prism_accessory_master_runtime.tsv")
    parser.add_argument("--out", type=pathlib.Path, default=ROOT / "Assets/StreamingAssets/PrismData/prism_item_thumbnail_map.tsv")
    parser.add_argument("--report", type=pathlib.Path, default=ROOT / "reverse_out/item_thumbnail_coverage.json")
    args = parser.parse_args()
    with args.master.open(encoding="utf-8-sig", newline="") as handle:
        master = list(csv.DictReader(handle, delimiter="\t"))
    if not master:
        raise SystemExit("Refusing to replace the index with an empty master dump.")
    prefabs, icons = catalog_index(args.catalog)
    rows, misses = build_rows(master, prefabs, icons)
    if not rows:
        raise SystemExit("No exact matches: inspect master resource names; do not invent mappings.")
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with args.out.open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=COLUMNS, delimiter="\t", lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    mapped = {row["prefab_name"] for row in rows}
    report = {"master_rows": len(master), "catalog_prefabs": len(prefabs), "mapped_prefabs": len(mapped),
              "mapped_records": len(rows), "unique_icons": len({row["icon_name"] for row in rows}),
              "source_counts": dict(collections.Counter(row["source"] for row in rows)),
              "unmatched_master": dict(misses), "unmapped_prefabs": sorted(set(prefabs) - mapped)}
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key != "unmapped_prefabs"}, indent=2))


if __name__ == "__main__":
    main()

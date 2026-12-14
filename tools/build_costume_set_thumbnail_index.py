"""Build wardrobe row thumbnails from MstCostumeSet, not matching product digits."""
import collections
import csv
import json
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parents[1]
DATA = ROOT / "Assets/StreamingAssets/PrismData"


def tsv(path):
    with path.open(encoding="utf-8-sig", newline="") as handle:
        return list(csv.DictReader(handle, delimiter="\t"))


def build(sets, costumes, hairs, accessories, icons, prefabs):
    body_by_id = {(int(r["costume_id"]), int(r["character_id"])): r for r in costumes if r["character_id"]}
    acce_by_id = {(int(r["product_id"]), int(r["character_id"])): r for r in accessories if r["product_type"] == "26"}
    hair_by_product = collections.defaultdict(list)
    attachments_by_product = collections.defaultdict(list)
    for accessory in accessories:
        if accessory["source"] == "game_master_hairstyle_attachment":
            attachments_by_product[(int(accessory["product_id"]), int(accessory["character_id"]))].append(accessory)
    for hair in hairs:
        for icon in hair["icon_candidates"].split(","):
            if re.fullmatch(r"product_icon_25_\d{7,}", icon): hair_by_product[(icon, int(hair["char_id"]))].append(hair)
    output, misses = [], collections.Counter()
    for item in sorted(sets, key=lambda item: (item["sort_id"], item["set_id"])):
        character = item["character_id"]
        body = body_by_id.get((item["costume_id"], character))
        if not body or int(body["resource_id"]) != item["body_resource_id"]:
            misses["no_verified_body"] += 1
            continue
        expected_body = "m_dress" + item["body_resource_prefab"].lower() + "_00.prefab"
        if body["prefab_name"].lower() != expected_body:
            raise ValueError(f"Body/master mismatch: {item['set_id']}")

        def part(role, product_type, product_id, accessory_type, prefab=""):
            name = f"product_icon_{product_type:02d}_{product_id:07d}"
            candidates = icons.get(name, set())
            if len(candidates) != 1: misses["missing_or_ambiguous_icon"] += 1
            return dict(role=role, productId=str(product_id), accessoryType=accessory_type, prefab=prefab,
                        iconName=name, iconBundle=next(iter(candidates)) if len(candidates) == 1 else "")

        parts = [part("body", 24, item["costume_id"], 0, body["prefab_name"])]
        def accessory_prefab(master):
            if not master: return ""
            prefix = "m_acce" + master["resource_prefab"].lower()
            # Follow ParseAccessoryFileName: exact character/hair first, then
            # the generic resource, never an unrelated hair variant.
            for char in dict.fromkeys((character, 0)):
                for suffix in (f"_{char:02d}_{item['hair_id']:03d}.prefab", f"_{char:02d}.prefab"):
                    if prefix + suffix in prefabs: return prefix + suffix
            return ""
        hair_icon = f"product_icon_25_{item['hairstyle_id']:07d}"
        hair_candidates = [h for h in hair_by_product.get((hair_icon, character), []) if int(h["hair_num"]) == item["hair_id"]]
        if item["hair_headwear_id"]:
            hair_candidates = [h for h in hair_candidates if int(h["variant"]) == item["hair_headwear_id"]]
        else:
            hair_candidates = [h for h in hair_candidates if int(h["variant"]) == 0]
        hair_prefabs = sorted({h["prefab_name"] for h in hair_candidates})
        parts.append(part("hair", 25, item["hairstyle_id"], 0, hair_prefabs[0] if len(hair_prefabs) == 1 else ""))
        for accessory in sorted(item["accessories"], key=lambda value: (value["type"], value["id"])):
            if accessory["character_id"] != character: raise ValueError("Cross-character accessory in set")
            master = acce_by_id.get((accessory["id"], character))
            if master:
                if int(master["resource_id"]) != accessory["resource_id"]: raise ValueError("Accessory resource changed")
            parts.append(part("accessory", 26, accessory["id"], accessory["type"],
                              accessory_prefab(master)))
        attachments = [dict(role="hairAttachment", productId=str(item["hairstyle_id"]), accessoryType=0,
                            prefab=accessory_prefab(master), iconName="", iconBundle="")
                       for master in attachments_by_product[(item["hairstyle_id"], character)]]
        output.append(dict(bodyPrefab=body["prefab_name"], characterId=str(character), costumeId=str(item["costume_id"]),
                           setId=str(item["set_id"]), sortId=item["sort_id"], costumeType=item["costume_type"], source="game_master_costume_set", parts=parts,
                           hairAttachments=attachments))
    return output, misses


def main():
    sets = json.loads((ROOT / "reverse_out/prism_costume_sets_runtime.json").read_text(encoding="utf-8"))
    icons, prefabs = collections.defaultdict(set), set()
    with (DATA / "asset_catalog.txt").open(encoding="utf-8-sig") as handle:
        for line in handle:
            cells = line.rstrip("\r\n").split("\t")
            if len(cells) != 3: continue
            kind, name, bundle = cells
            if kind == "Sprite" and re.fullmatch(r"product_icon_(24|25|26)_\d{7,}", name): icons[name].add(bundle)
            elif kind == "AssetBundle" and name.lower().startswith("m_acce_") and name.endswith(".prefab"): prefabs.add(name.lower())
    output, misses = build(sets, tsv(DATA / "prism_costume_master_map.tsv"), tsv(DATA / "prism_hairstyle_master_map.tsv"),
                           tsv(ROOT / "reverse_out/prism_accessory_master_runtime.tsv"), icons, prefabs)
    if not output: raise SystemExit("Refusing to publish empty outfit index")
    (DATA / "prism_costume_set_thumbnails.json").write_text(json.dumps(dict(sets=output), ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    report = dict(gameSets=len(sets), mappedSets=len(output), bodyCharacterPairs=len({(s["bodyPrefab"], s["characterId"]) for s in output}),
                  parts=sum(len(s["parts"]) for s in output), missing=dict(misses),
                  screenshotExamples=[s for s in output if s["characterId"] == "20" and s["bodyPrefab"].split("_")[2] in ("0854", "2249", "0796", "2168")])
    (ROOT / "reverse_out/costume_set_thumbnail_coverage.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: v for k, v in report.items() if k != "screenshotExamples"}, indent=2))
    for example in report["screenshotExamples"]:
        print(example["bodyPrefab"], "=>", [(p["role"], p["productId"], bool(p["iconBundle"])) for p in example["parts"]])


if __name__ == "__main__":
    main()

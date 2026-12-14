"""Read real C-drive clip bindings once, outside the Player's UI/load path."""
from __future__ import annotations
import argparse
import csv
import json
import pathlib
import time
import zlib

import UnityPy

ROOT = pathlib.Path(__file__).resolve().parents[1]
DATA = ROOT / "Assets/StreamingAssets/PrismData"
GAME = pathlib.Path("C:/Users/Akuuus/AppData/LocalLow/BNE/imasscprism/D")
INSTALL = pathlib.Path("C:/DMMGAMES/SONGforPRISM/imasscprism_Data/StreamingAssets/L")
LIP_HASHES = {zlib.crc32(name.encode()) for name in ("LipA", "LipI", "LipU", "LipE", "LipO")}
CACHE_VERSION = 2


def binding_role(tree):
    bindings = tree.get("m_ClipBindingConstant", {}).get("genericBindings", [])
    if not tree.get("m_Legacy") and any(b["typeID"] == 95 and b["customType"] == 8 for b in bindings):
        return "Humanoid"
    if bindings and all(b["typeID"] == 4 and b["attribute"] == 1 and b["path"] in LIP_HASHES for b in bindings):
        return "Lip"
    return "Generic" if bindings else "Empty"


def aliases():
    result = {}
    for line in (DATA / "prism_game_bundle_aliases.tsv").read_text(encoding="utf-8-sig").splitlines():
        cols = line.split("\t")
        if len(cols) >= 2 and len(cols[0]) == 26:
            result[cols[0]] = cols[1]
    return result


def locate(bundle, mapping):
    for name in dict.fromkeys((bundle, mapping.get(bundle, bundle))):
        for root in (GAME, INSTALL):
            for path in (root / name[:2] / name, root / name):
                if path.is_file():
                    return path
    return None


def read_bundle(path):
    data = path.read_bytes()
    if data[4:12] == b"UnityFS\0": data = data[4:]
    env = UnityPy.load(data)
    addresses = {}
    body_refs = {}
    containers = []
    for obj in env.objects:
        if obj.type.name == "AssetBundle":
            tree = obj.read_typetree()
            for name, item in tree.get("m_Container", []):
                containers.append(name)
                pointer = item["asset"]
                if pointer["m_FileID"] == 0:
                    addresses.setdefault(pointer["m_PathID"], []).append(name)
    body_asset_ids = {pid for pid, names in addresses.items() if any(n.lower().endswith("_body.asset") for n in names)}
    for obj in env.objects:
        if obj.path_id not in body_asset_ids or obj.type.name != "MonoBehaviour": continue
        tree = obj.read_typetree()
        pointer = tree.get("clip", {})
        if pointer.get("m_FileID") == 0:
            body_refs[pointer.get("m_PathID")] = next(n for n in addresses[obj.path_id] if n.lower().endswith("_body.asset"))
    results = []
    for obj in env.objects:
        if obj.type.name != "AnimationClip": continue
        tree = obj.read_typetree()
        muscle = tree.get("m_MuscleClip", {})
        duration = max(0, muscle.get("m_StopTime", 0) - muscle.get("m_StartTime", 0))
        own = addresses.get(obj.path_id, [])
        body = body_refs.get(obj.path_id, "")
        # Internal Timeline/Controller recordings require their parent graph;
        # standalone .anim and explicit BodyAnimationAsset.clip are addressable.
        standalone = next((n for n in own if n.lower().endswith(".anim")), "")
        results.append(dict(name=tree["m_Name"], pathId=obj.path_id, cab=obj.assets_file.name, role=binding_role(tree),
                            length=duration, body=body, address=standalone, standalone=bool(body or standalone)))
    return results


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--limit", type=int, default=0)
    parser.add_argument("--cache", type=pathlib.Path, default=pathlib.Path("C:/Users/Akuuus/Desktop/PrismViewer_logs/animation_clip_scan_20261118.json"))
    parser.add_argument("--output", type=pathlib.Path, default=DATA / "prism_animation_clip_catalog.tsv")
    args = parser.parse_args()
    bundles = set()
    with (DATA / "asset_catalog.txt").open(encoding="utf-8-sig") as stream:
        for line in stream:
            if line.startswith("AnimationClip\t"):
                cols = line.rstrip("\r\n").split("\t")
                if len(cols) >= 3: bundles.add(cols[2])
    # Verified full live source absent from the legacy index.
    bundles.add("QMBZICCZPBSFEOK47R2ASUXF64")
    mapping = aliases()
    try:
        cache = json.loads(args.cache.read_text(encoding="utf-8"))
        if cache.get("version") != CACHE_VERSION: cache = {}
    except (FileNotFoundError, ValueError): cache = {}
    cache.setdefault("version", CACHE_VERSION); cache.setdefault("files", {})
    records, errors = [], []
    started = time.monotonic()
    stats = dict(missing=0, parsed=0, reused=0)
    wanted = sorted(bundles)[:args.limit or None]
    for number, bundle in enumerate(wanted, 1):
        path = locate(bundle, mapping)
        if path is None:
            stats["missing"] += 1
            continue
        stat = path.stat(); signature = [stat.st_size, stat.st_mtime_ns]
        key = str(path)
        prior = cache["files"].get(key)
        try:
            if prior and prior["signature"] == signature:
                clips = prior["clips"]; stats["reused"] += 1
            else:
                clips = read_bundle(path); stats["parsed"] += 1
                cache["files"][key] = dict(signature=signature, clips=clips)
            records.extend(dict(bundle=bundle, **clip) for clip in clips)
        except Exception as ex:
            errors.append(dict(bundle=bundle, error=str(ex)))
        if number % 250 == 0:
            args.cache.parent.mkdir(parents=True, exist_ok=True)
            args.cache.write_text(json.dumps(cache, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
            print(json.dumps(dict(done=number, total=len(wanted), seconds=round(time.monotonic()-started, 1), **stats)), flush=True)
            time.sleep(.01)
    args.cache.parent.mkdir(parents=True, exist_ok=True)
    args.cache.write_text(json.dumps(cache, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, delimiter="\t", lineterminator="\n")
        writer.writerow(["bundle", "name", "role", "length", "pathId", "address", "body", "cab"])
        for record in records:
            if record["standalone"]:
                writer.writerow([record[k] for k in ("bundle", "name", "role", "length", "pathId", "address", "body", "cab")])
    summary = dict(bundles=len(wanted), records=len(records), standalone=sum(r["standalone"] for r in records),
                   humanoid=sum(r["standalone"] and r["role"] == "Humanoid" for r in records), errors=errors,
                   seconds=round(time.monotonic()-started, 2), **stats)
    print(json.dumps(summary, ensure_ascii=True), flush=True)


if __name__ == "__main__": main()

"""Generate the compact Viewer SD catalog from the verified SD inventory."""

import argparse
from collections import defaultdict
import json
import os
from pathlib import Path
import re

import UnityPy

from find_sd_models import DATA, PROJECT, ROOTS, table
from index_game_bundle_headers import scan_one


def generate(report):
    aliases = {r[0]: (r[1], r[2]) for r in table(DATA / "prism_game_bundle_aliases.tsv")}
    recovered_shaders = set(re.findall(r'new Entry\("([A-Z2-7]{24,28})"', (PROJECT /
        "Assets/Scripts/RecoveredPrismOriginalShaders.cs").read_text(encoding="utf-8-sig")))
    reverse = defaultdict(set)
    for old, (installed, _) in aliases.items():
        reverse[installed].add(old)

    def canonical(installed):
        candidates = reverse[installed]
        shaders = candidates & recovered_shaders
        if len(shaders) == 1:
            return next(iter(shaders))
        return next(iter(candidates)) if len(candidates) == 1 else installed
    deps = json.loads((DATA / "prism_dep_map.json").read_bytes())
    for row in table(DATA / "prism_game_dependency_additions.tsv"):
        deps.setdefault(row[0], []).append(row[1])
    known = defaultdict(set)
    for _, (installed, cabs) in aliases.items():
        for cab in cabs.split(","):
            known[cab].add(installed)
    files = {}
    headers = {}

    def locate(bundle):
        if bundle not in files:
            actual = aliases.get(bundle, (bundle, ""))[0]
            files[bundle] = next((root / key[:2] / key for key in dict.fromkeys([bundle, actual])
                                  for root in ROOTS if (root / key[:2] / key).is_file()), None)
        return files[bundle]

    def parse_header(path):
        if path not in headers:
            headers[path] = scan_one(path)
        info = headers[path]
        if info:
            for cab in info["nodes"]:
                if cab.startswith("CAB-") and not cab.endswith(".resS"):
                    known[cab].add(path.name)

    seen = set()
    def closure(bundle):
        if bundle in seen:
            return
        seen.add(bundle)
        file = locate(bundle)
        if file:
            parse_header(file)
        for dep in deps.get(bundle, []):
            closure(dep)

    for row in report["assets"]:
        closure(row["catalog_bundle"])
    additional = {}
    needed = set()
    for row in report["assets"]:
        if row["role"] == "base_rig" or row["local_status"] != "source_verified":
            continue
        # The old index never decoded these roots. Their missing dependency
        # edges must be reconstructed from their exact serialized externals.
        if row["catalog_bundle"] in deps:
            continue
        path = Path(row["local_path"])
        raw = path.read_bytes()
        env = UnityPy.load(raw if raw.startswith(b"UnityFS\0") else raw[4:])
        cabs = {ext.name for sf in {obj.assets_file for obj in env.objects} for ext in sf.externals}
        additional[row["catalog_bundle"]] = cabs
        needed.update(cabs)
    pending = needed - known.keys()
    # Narrow the initial search by the catalog's SD asset addresses. If a
    # referenced CAB stays unresolved, search file headers only (no payload).
    for kind, address, bundle, *_ in table(DATA / "asset_catalog.txt"):
        if kind == "AssetBundle" and re.search(r"(?:^|/)sd_|face", address, re.I):
            path = locate(bundle)
            if path:
                parse_header(path)
    pending = needed - known.keys()
    if pending:
        print(f"Searching installed headers for {len(pending)} missing SD CABs", flush=True)
        for root in ROOTS:
            for folder, _, names in os.walk(root):
                for name in names:
                    if not pending:
                        break
                    path = Path(folder) / name
                    if path in headers or not re.fullmatch(r"[A-Z2-7]{24,28}", name):
                        continue
                    info = scan_one(path)
                    if info:
                        for cab in pending.intersection(info["nodes"]):
                            known[cab].add(name)
                            pending.remove(cab)
                if not pending:
                    break
            if not pending:
                break

    parts = []
    for a in report["assets"]:
        if a["role"] == "base_rig":
            continue
        bundle = a["catalog_bundle"]
        deps_exact = set()
        missing = []
        for cab in sorted(additional.get(bundle, [])):
            exact = {key for key in known[cab] if locate(key)}
            if len(exact) == 1:
                deps_exact.update(exact)
            elif len(exact) != 1:
                missing.append(cab)
        if a["role"] in {"hair", "head"}:
            char = a["asset"].split("_")[2].split(".")[0]
        elif a["role"] == "acce":
            char = a["asset"].rsplit("_", 1)[1].split(".")[0]
        else:
            match = re.match(r"sd_dress_\d+_(\d{2})[a-z]", a["asset"])
            char = match[1] if match else "00"
        total = len(a.get("mesh_bindings", []))
        available = a["local_status"] == "source_verified" and not missing and a["resolved_meshes"] == total and total > 0
        mesh_deps = {m["mesh_bundle"] for m in a.get("mesh_bindings", []) if "mesh_bundle" in m}
        mesh_deps.discard(a.get("local_bundle"))
        parts.append({"role": a["role"], "id": char, "address": a["address"], "bundle": bundle,
                      "available": available, "deps": sorted({canonical(key) for key in deps_exact | mesh_deps}),
                      "missing": missing, "meshCount": total})
    return {"parts": parts}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, default=PROJECT / "reverse_out/sd_models_verified_20261123.json")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    data = generate(json.loads(args.report.read_bytes()))
    with args.output.open("x", encoding="utf-8") as f:
        json.dump(data, f, separators=(",", ":"))
        f.write("\n")
    print("parts", len(data["parts"]), "available", sum(p["available"] for p in data["parts"]))
    for row in data["parts"]:
        if not row["available"]:
            print(row["address"], row["missing"])

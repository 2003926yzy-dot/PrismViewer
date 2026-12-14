"""Index original SD prefabs and verify their exact mesh pointers in the local game."""

import argparse
from collections import defaultdict
import json
import os
from pathlib import Path
import re

import UnityPy
from lz4.block import LZ4BlockError

from index_game_bundle_headers import scan_one


PROJECT = Path(__file__).resolve().parents[1]
DATA = PROJECT / "Assets/StreamingAssets/PrismData"
PREFAB = re.compile(r"sd_(head|hair|dress|acce)_\w+\.prefab", re.I)
MOTION = re.compile(r"motsd_\w+\.anim", re.I)
BASE = "sd_body_00.fbx"
ROOTS = [
    Path(os.environ["LOCALAPPDATA"]).parent / "LocalLow/BNE/imasscprism/D",
    Path("C:/DMMGAMES/SONGforPRISM/imasscprism_Data/StreamingAssets/L"),
]


def table(path):
    with path.open(encoding="utf-8-sig") as stream:
        for row in stream:
            if row.strip() and not row.startswith("#"):
                yield row.rstrip("\r\n").split("\t")


def discover():
    entries = {}
    motions = {}
    for kind, address, bundle, *_ in table(DATA / "asset_catalog.txt"):
        if kind != "AssetBundle":
            continue
        base = address.rsplit("/", 1)[-1].lower()
        match = PREFAB.fullmatch(base)
        if match or base == BASE:
            key = (address, bundle)
            entries[key] = {"asset": base, "role": match[1].lower() if match else "base_rig",
                            "address": address, "catalog_bundle": bundle}
        if MOTION.fullmatch(base):
            motions[(address, bundle)] = {"asset": base, "address": address, "catalog_bundle": bundle}
    return (sorted(entries.values(), key=lambda row: (row["role"], row["asset"])),
            sorted(motions.values(), key=lambda row: row["asset"]))


def build(header_index=None):
    entries, motions = discover()
    aliases = {old: (new, cab) for old, new, cab, *_ in table(DATA / "prism_game_bundle_aliases.tsv")}
    dependencies = json.loads((DATA / "prism_dep_map.json").read_bytes())
    for row in table(DATA / "prism_game_dependency_additions.tsv"):
        dependencies.setdefault(row[0], []).append(row[1])
    paths = {}
    header_cache = {}
    decode_failures = {}
    read_bytes = 0

    def header(path):
        if path not in header_cache:
            header_cache[path] = scan_one(path)
        return header_cache[path]

    def find(bundle):
        if bundle not in paths:
            paths[bundle] = None
            alias, identity = aliases.get(bundle, (bundle, ""))
            for key in dict.fromkeys([bundle, alias]):
                for root in ROOTS:
                    path = root / key[:2] / key
                    if not path.is_file():
                        continue
                    info = header(path)
                    if info and (key == bundle or set(identity.split(",")).issubset(info["nodes"])):
                        paths[bundle] = path
                        return path
        return paths[bundle]

    def unpack(path):
        nonlocal read_bytes
        if path in decode_failures:
            return None
        size = path.stat().st_size
        if size > 16 * 1048576 or read_bytes + size > 384 * 1048576:
            raise ValueError(f"SD scan payload budget exceeded: {path.name}")
        read_bytes += size
        payload = path.read_bytes()
        try:
            return UnityPy.load(payload if payload.startswith(b"UnityFS\0") else payload[4:])
        except (LZ4BlockError, EOFError, OSError) as error:
            decode_failures[path] = str(error)
            return None

    wanted = set()
    for entry in entries:
        path = find(entry["catalog_bundle"])
        if path is None:
            entry["local_status"] = "no_matching_local_bundle"
            continue
        entry["local_bundle"] = path.name
        entry["local_path"] = path.as_posix()
        env = unpack(path)
        if env is None:
            entry["local_status"] = "local_bundle_unreadable"
            continue
        container = env.container
        root = container[entry["address"]].deref() if entry["address"] in container else None
        allowed_type = "Mesh" if entry["role"] == "base_rig" else "GameObject"
        if root is None or root.type.name != allowed_type:
            entry["local_status"] = "catalog_address_not_found_in_bundle"
            continue
        entry["local_status"] = "source_verified"
        entry["root_type"] = root.type.name
        entry["root_name"] = root.peek_name()
        entry["mesh_bindings"] = bindings = []
        entry["avatars_in_bundle"] = [obj.peek_name() for obj in env.objects if obj.type.name == "Avatar"]
        for obj in env.objects:
            kind = obj.type.name
            if kind not in ("SkinnedMeshRenderer", "MeshFilter"):
                continue
            tree = obj.read_typetree()
            pointer = tree["m_Mesh"]
            if not pointer["m_PathID"]:
                continue
            index = pointer["m_FileID"]
            cab = obj.assets_file.externals[index - 1].name if index else obj.assets_file.name
            bones = sum(p["m_PathID"] != 0 for p in tree.get("m_Bones", []))
            bindings.append({"renderer_type": kind, "bone_bindings": bones, "mesh_cab": cab,
                             "mesh_path_id": pointer["m_PathID"]})
            wanted.add(cab)

    # Restrict the physical search to the published dependency graph and exact
    # CAB aliases. This is not a full scan of the game drive or its downloads.
    visited = set()
    pending = [row["catalog_bundle"] for row in entries]
    by_cab = defaultdict(set)
    while pending:
        bundle = pending.pop()
        if bundle in visited:
            continue
        visited.add(bundle)
        pending.extend(dependencies.get(bundle, []))
        path = find(bundle)
        if path:
            for cab in wanted.intersection(header(path)["nodes"]):
                by_cab[cab].add(path)
    for old, (_, identity) in aliases.items():
        hit = wanted.intersection(identity.split(","))
        if not hit:
            continue
        path = find(old)
        if path:
            for cab in hit.intersection(header(path)["nodes"]):
                by_cab[cab].add(path)
    if header_index is not None:
        for record in json.loads(header_index.read_bytes()):
            hit = wanted.intersection(record["nodes"])
            if not hit:
                continue
            path = find(record["file"])
            if path:
                for cab in hit.intersection(header(path)["nodes"]):
                    by_cab[cab].add(path)

    cached_meshes = {}
    for entry in entries:
        for binding in entry.get("mesh_bindings", []):
            key = binding["mesh_cab"], binding["mesh_path_id"]
            matches = []
            for path in sorted(by_cab[key[0]]):
                if path not in cached_meshes:
                    env = unpack(path)
                    cached_meshes[path] = {
                        (obj.assets_file.name, obj.path_id): (mesh.m_Name, mesh.m_VertexData.m_VertexCount)
                        for obj in env.objects if obj.type.name == "Mesh" for mesh in (obj.read(),)
                    } if env else {}
                mesh = cached_meshes[path].get(key)
                if mesh and mesh[1] > 0:
                    matches.append((path, mesh))
            if len(matches) == 1:
                path, (name, vertices) = matches[0]
                binding.update(mesh=name, vertices=vertices, mesh_bundle=path.name)
            elif matches:
                binding["ambiguous_local_mesh_bundles"] = [path.name for path, _ in matches]
        bindings = entry.get("mesh_bindings", [])
        entry["resolved_meshes"] = sum("mesh" in binding for binding in bindings)

    counts = {role: {"catalog": sum(e["role"] == role for e in entries),
                     "verified_addresses": sum(e["role"] == role and e["local_status"] == "source_verified" for e in entries),
                     "with_resolved_mesh": sum(e["role"] == role and e["resolved_meshes"] > 0 for e in entries)}
              for role in sorted({e["role"] for e in entries})}
    for motion in motions:
        path = find(motion["catalog_bundle"])
        if path is not None:
            motion["local_path"] = path.as_posix()
    return {"scope": "local game catalog and installed bundles", "summary": counts,
            "files_with_checked_headers": len(header_cache), "payload_bytes_read": read_bytes,
            "decode_failures": {p.as_posix(): error for p, error in decode_failures.items()},
            "assets": entries,
            "motion_catalog": {"catalog_count": len(motions),
                               "with_local_bundle_header": sum("local_path" in motion for motion in motions),
                               "clips_verified": False, "entries": motions}}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--header-index", type=Path, help="Installed bundle index from index_game_bundle_headers.py")
    args = parser.parse_args()
    report = build(args.header_index)
    with args.output.open("x", encoding="utf-8") as stream:
        json.dump(report, stream, indent=2, ensure_ascii=False)
        stream.write("\n")
    print(json.dumps(report["summary"]))

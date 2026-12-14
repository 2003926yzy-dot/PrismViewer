"""Audit original numbered stage roots in prefabs and Unity scenes (read-only game access)."""

import argparse
from collections import defaultdict
from datetime import datetime
from functools import lru_cache
import json
import os
from pathlib import Path
import re

import UnityPy
from lz4.block import LZ4BlockError

from find_sd_models import DATA, ROOTS, table
from index_game_bundle_headers import scan_one

STAGE = re.compile(r"stage_\d{6}", re.I)
MV = re.compile(r"\d{3}_[a-z0-9]+\.unity", re.I)
# Addresses absent from the old file index. The current UnityFS package has
# the named scene and the original Stage node; the Player also verifies the address.
CURRENT_SCENES = {
    "stage_000860": ("HQPBAXDEPR3EXCNC4LBFZMWNYM", "100_noctaz.unity"),
    "stage_001340": ("S3I5SBWYOD76UF7TCZBV2G4VGE", "110_mellow.unity"),
}
# Keep explicitly supported MV variants even when a verified standalone
# prefab already exists for the same stage.
SUPPORTED_MV_VARIANTS = {
    "stage_000500": [
        ("DXM62EGETS35NLXLNVAADZWKAM", "019_fuysos.unity"),
        ("DK6FXUZ35OI3PWGU4RLCNIG3W4", "043_damasc.unity"),
    ],
}


def build(collect_gaps=None):
    aliases = {row[0]: row[1] for row in table(DATA / "prism_game_bundle_aliases.tsv")}
    deps = json.loads((DATA / "prism_dep_map.json").read_bytes())
    for row in table(DATA / "prism_game_dependency_additions.tsv"):
        if row[0] != "bundle":
            deps.setdefault(row[0], []).append(row[1])

    @lru_cache(maxsize=4096)
    def path(bundle):
        return next((root / key[:2] / key for key in dict.fromkeys((bundle, aliases.get(bundle, bundle)))
                     for root in ROOTS if (root / key[:2] / key).is_file()), None)

    @lru_cache(maxsize=4096)
    def cabs(bundle):
        file = path(bundle)
        return set((scan_one(file) or {}).get("nodes", ())) if file else set()

    def closure(bundle):
        seen, found, todo = set(), set(), [bundle]
        while todo:
            key = todo.pop()
            if key in seen:
                continue
            seen.add(key)
            found.update(cabs(key))
            todo.extend(deps.get(key, ()))
        return found

    prefabs, unity, names = defaultdict(set), defaultdict(set), defaultdict(set)
    for kind, address, bundle, *_ in table(DATA / "asset_catalog.txt"):
        filename = address.rsplit("/", 1)[-1].lower()
        if kind == "AssetBundle":
            if filename.endswith(".prefab") and STAGE.fullmatch(filename[:-7]):
                prefabs[filename[:-7]].add((bundle, address))
            elif filename.endswith(".unity"):
                unity[bundle].add(address)
        elif kind == "GameObject" and STAGE.fullmatch(address):
            names[bundle].add(address.lower())
    scenes = defaultdict(set)
    for bundle, addresses in unity.items():
        for stage in names[bundle]:
            scenes[stage].update((bundle, address) for address in addresses)
    for stage, source in CURRENT_SCENES.items():
        scenes[stage].add(source)

    @lru_cache(maxsize=2)
    def parse(bundle):
        file = path(bundle)
        if file is None:
            return None
        if file.stat().st_size > 24 * 2**20:
            raise ValueError("budget")
        data = file.read_bytes()
        env = UnityPy.load(data if data.startswith(b"UnityFS\0") else data[4:])
        names, links, meshes = {}, {}, []
        for obj in env.objects:
            f = obj.assets_file
            if obj.type.name == "GameObject":
                names[f.name, obj.path_id] = obj.peek_name()
            elif obj.type.name == "Transform":
                t = obj.read_typetree()
                links[f.name, obj.path_id] = (t["m_GameObject"]["m_PathID"], t["m_Father"]["m_PathID"])
            elif obj.type.name in ("MeshFilter", "SkinnedMeshRenderer"):
                t = obj.read_typetree()
                p = t["m_Mesh"]
                if p["m_PathID"]:
                    i = p["m_FileID"]
                    meshes.append((f.name, t["m_GameObject"]["m_PathID"],
                                   f.externals[i-1].name if i else f.name, p["m_PathID"]))
        return names, links, meshes

    def inspect(stage, bundle, is_scene):
        try:
            parsed = parse(bundle)
            if parsed is None:
                return "", 0, "missing"
            names, links, meshes = parsed
            paths = {}

            def hierarchy(key):
                if key not in paths:
                    space, _ = key
                    obj, parent = links[key]
                    head = hierarchy((space, parent)) if (space, parent) in links else ()
                    paths[key] = head + (names.get((space, obj), ""),)
                return paths[key]

            for key in links:
                hierarchy(key)
            roots = [(key, parts) for key, parts in paths.items()
                     if parts[-1].lower() == stage and stage not in map(str.lower, parts[:-1])
                     and (is_scene or len(parts) == 1)]
            if len(roots) != 1:
                return "", 0, "root-unverified"
            (space, _), prefix = roots[0]
            objects = {links[key][0] for key, parts in paths.items()
                       if key[0] == space and parts[:len(prefix)] == prefix}
            referenced = [(cab, path_id) for f, go, cab, path_id in meshes if f == space and go in objects]
            if not referenced:
                return "/".join(prefix), 0, "no-mesh"
            known_cabs = closure(bundle) | {"unity default resources"}
            missing = {(cab, path_id) for cab, path_id in referenced if cab not in known_cabs}
            if collect_gaps is not None and missing:
                collect_gaps[bundle].update(missing)
            status = "dependency" if missing else "verified"
            return "/".join(prefix), len(referenced), status
        except (OSError, ValueError, KeyError, IndexError, RuntimeError, LZ4BlockError) as exc:
            print(f"Unreadable {stage} {bundle}: {exc}", flush=True)
            return "", 0, "unreadable"

    result = []
    for stage in sorted(prefabs.keys() | scenes.keys()):
        verified = False
        for bundle, address in sorted(prefabs[stage]):
            root, meshes, status = inspect(stage, bundle, False)
            result.append((stage, "prefab", bundle, address, root, meshes, status))
            verified |= status == "verified"
        if verified:
            for bundle, address in SUPPORTED_MV_VARIANTS.get(stage, ()):
                root, meshes, status = inspect(stage, bundle, True)
                result.append((stage, "unity", bundle, address, root, meshes, status))
        if verified or not scenes[stage]:
            continue
        # A scene-only variant is represented by the actual serialized subtree
        # from an MV if present, without guessing a prefab or substituting a stage.
        candidates = sorted(scenes[stage], key=lambda row: (path(row[0]) is None,
                            MV.fullmatch(row[1].rsplit("/", 1)[-1]) is None, row[1], row[0]))
        inspected = [(*source, *inspect(stage, source[0], True)) for source in candidates]
        bundle, address, root, meshes, status = next(
            (row for row in inspected if row[-1] == "verified"), inspected[0])
        result.append((stage, "unity", bundle, address, root, meshes, status))
    return result


def resolve_missing_meshes(gaps, recent_since=None, all_fbx=False):
    aliases = {row[0]: row[1] for row in table(DATA / "prism_game_bundle_aliases.tsv")}
    wanted = {cab for refs in gaps.values() for cab, _ in refs}
    candidate_keys = set()
    for kind, address, bundle, *_ in table(DATA / "asset_catalog.txt"):
        if kind == "AssetBundle" and address.endswith(".fbx") and (all_fbx or re.search(
            r"stage|audien|kyaku|bgmodel|common|comon|prism|lightstand", address, re.I
        )):
            candidate_keys.add(bundle)
    if recent_since is not None:
        cutoff = datetime.fromisoformat(recent_since).timestamp()
        for root in ROOTS:
            if not root.is_dir():
                continue
            for shard in os.scandir(root):
                if not re.fullmatch(r"[A-Z2-7]{2}", shard.name) or not shard.is_dir():
                    continue
                for item in os.scandir(shard.path):
                    if re.fullmatch(r"[A-Z2-7]{24,27}", item.name) and item.stat().st_mtime >= cutoff:
                        candidate_keys.add(item.name)
    # Aliases already indexed by the recovery audit are exact CAB identities.
    for catalog, actual, names, *_ in table(DATA / "prism_game_bundle_aliases.tsv"):
        if wanted.intersection(names.split(",")):
            candidate_keys.add(catalog)
    meshes = defaultdict(dict)
    for bundle in sorted(candidate_keys):
        file = next((root / key[:2] / key for key in dict.fromkeys((bundle, aliases.get(bundle, bundle)))
                     for root in ROOTS if (root / key[:2] / key).is_file()), None)
        if file is None:
            continue
        matched = wanted.intersection((scan_one(file) or {}).get("nodes", ()))
        if not matched or file.stat().st_size > 24 * 2**20:
            continue
        try:
            data = file.read_bytes()
            env = UnityPy.load(data if data.startswith(b"UnityFS\0") else data[4:])
            for obj in env.objects:
                if obj.type.name == "Mesh" and obj.assets_file.name in matched:
                    meshes[obj.assets_file.name, obj.path_id].setdefault(file, bundle)
        except (ValueError, LZ4BlockError):
            continue
    verified = defaultdict(set)
    for owner, refs in gaps.items():
        for cab, path_id in refs:
            matches = meshes.get((cab, path_id), {})
            if len(matches) == 1:
                verified[owner, next(iter(matches.values())), cab].add(path_id)
    return [
        (owner, source, cab, "current_game_Scene_Mesh_PPtr_" + ",".join(map(str, sorted(path_ids))))
        for (owner, source, cab), path_ids in sorted(verified.items())
    ]


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("output", type=Path)
    cli.add_argument("--mesh-additions", type=Path)
    cli.add_argument("--player-log", type=Path, action="append", default=[])
    cli.add_argument("--scan-downloaded-since", help="Scan recent local bundle headers (local ISO time)")
    cli.add_argument("--all-fbx", action="store_true", help="Include every indexed FBX in the exact mesh reference audit")
    args = cli.parse_args()
    if args.output.exists():
        raise FileExistsError(args.output)
    gaps = defaultdict(set) if args.mesh_additions else None
    rows = build(gaps)
    failed = {bundle for log in args.player_log for bundle in re.findall(
        r"\[AssembledStagePlayer\] NOT READY .*? bundle=([A-Z2-7]+):", log.read_text(encoding="utf-8-sig", errors="replace"))}
    rows = [(*row[:-1], "preview-unverified") if row[2] in failed and row[-1] == "verified" else row for row in rows]
    args.output.write_text(
        "# stage\tkind\tbundle\taddress\toriginal_root_path\tmesh_slots\tstatus\n"
        + "".join("\t".join(map(str, row)) + "\n" for row in rows), encoding="utf-8")
    counts = defaultdict(int)
    for _, kind, *_, status in rows:
        counts[kind, status] += 1
    print(dict(counts))
    if args.mesh_additions:
        if args.mesh_additions.exists():
            raise FileExistsError(args.mesh_additions)
        additions = resolve_missing_meshes(gaps, args.scan_downloaded_since, args.all_fbx)
        args.mesh_additions.write_text("".join("\t".join(row) + "\n" for row in additions), encoding="utf-8")
        print(f"Verified exact mesh dependency additions: {len(additions)}")

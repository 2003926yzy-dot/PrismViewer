"""Audit exact stage video/camera-screen bindings in locally installed game bundles."""
import argparse
from collections import Counter, defaultdict
from functools import lru_cache
import json
from pathlib import Path
import re

import UnityPy

from find_sd_models import DATA, ROOTS, table
from inspect_scene_ldr_bloom import Bundles


STAGE = re.compile(r"stage_\d{6}", re.I)
MV = re.compile(r"(?:\d{3}_[a-z0-9_]+)\.unity", re.I)


class GameBundles(Bundles):
    def __init__(self, roots, dependencies, aliases, media, index):
        self.roots = roots
        self.dependencies = dependencies
        self.aliases = aliases
        self.files = {}
        self.sources = {}
        self.loaded = {}
        self.missing = []
        self.media = media
        self.index = index

    @staticmethod
    def pointer_key(owner, ptr):
        f = owner.assets_file
        name = f.name if ptr["m_FileID"] == 0 else f.externals[ptr["m_FileID"] - 1].path.rsplit("/", 1)[-1]
        return name, ptr["m_PathID"]

    def resolve_movie(self, owner, ptr, title):
        if ptr["m_FileID"] and ptr["m_PathID"]:
            for key in self.media.get(title.casefold(), []):
                self.load(key)
        return self.resolve(owner, ptr)

    def load(self, key):
        if key not in self.loaded:
            self.loaded[key] = None
            for token in [key, *self.aliases.get(key, [])]:
                for root in self.roots:
                    path = root / token[:2] / token
                    if not path.is_file():
                        continue
                    # UnityPy keeps large payloads lazy if supplied a stream.
                    with path.open("rb") as f:
                        head = f.read(12)
                    if head[4:11] == b"UnityFS":
                        env = UnityPy.load(path.read_bytes()[4:])
                    elif head.startswith(b"UnityFS"):
                        env = UnityPy.load(str(path))
                    else:
                        raise ValueError(f"Invalid bundle: {path}")
                    bundle = next(iter(env.files.values()))
                    for name, asset_file in bundle.files.items():
                        if hasattr(asset_file, "objects"):
                            self.files.setdefault(name, asset_file)
                            self.sources.setdefault(name, key)
                    self.loaded[key] = env
                    return env
        return self.loaded[key]

    def resolve(self, owner, ptr):
        if not ptr["m_PathID"] or not ptr["m_FileID"]:
            return super().resolve(owner, ptr)
        f = owner.assets_file
        name = f.externals[ptr["m_FileID"] - 1].path.rsplit("/", 1)[-1]
        if name not in self.files:
            # Only examine the actual dependency closure; a filename resemblance
            # isn't enough to associate a media asset with a stage.
            todo = list(self.dependencies.get(self.sources[f.name], []))
            seen = set()
            for key in todo:
                if key in seen:
                    continue
                seen.add(key)
                self.load(key)
                if name in self.files:
                    break
                todo.extend(self.dependencies.get(key, []))
        if name not in self.files:
            keys = self.index.get(name, ())
            if len(keys) == 1:
                self.load(next(iter(keys)))
        return super().resolve(owner, ptr)


def sources(all_mv):
    selected = defaultdict(set)
    media = defaultdict(set)
    for stage, kind, bundle, addr, root, _, state in table(DATA / "prism_assembled_stage_catalog.tsv"):
        if state == "verified":
            selected[bundle].add((stage, kind, addr, root))
    addresses = defaultdict(set)
    hints = defaultdict(set)
    for kind, name, bundle, *_ in table(DATA / "asset_catalog.txt"):
        short = name.rsplit("/", 1)[-1]
        if all_mv and kind == "AssetBundle" and MV.fullmatch(short):
            addresses[bundle].add(name)
        elif all_mv and kind == "GameObject" and STAGE.fullmatch(name):
            hints[bundle].add(name.lower())
        if kind == "AssetBundle" and short.lower().endswith(('.bytes', '.usm', '.mp4', '.playable')):
            media[short.rsplit('.', 1)[0].casefold()].add(bundle)
    if all_mv:
        for bundle in sorted(addresses.keys() & hints.keys()):
            for addr in sorted(addresses[bundle]):
                for stage in sorted(hints[bundle]):
                    if not any(row[0] == stage for row in selected[bundle]):
                        selected[bundle].add((stage, "unity", addr, ""))
    return selected, media


def inspect(bundles, key, descriptors):
    env = bundles.load(key)
    if env is None:
        raise FileNotFoundError(key)
    for _, kind, addr, _ in descriptors:
        if kind == "unity":
            match = MV.fullmatch(Path(addr).name)
            if match:
                stem = match[0].split('_', 1)[1].rsplit('.', 1)[0].casefold()
                for candidate in bundles.media.get(stem, []):
                    bundles.load(candidate)  # PPtr resolution still requires its exact CAB and path ID.
    objects = list(env.objects)
    to_key = lambda obj: (obj.assets_file.name, obj.path_id)
    gos = {to_key(obj): obj for obj in objects if obj.type.name == "GameObject"}
    paths = {}
    for obj in objects:
        if obj.type.name not in {"Transform", "RectTransform"}:
            continue
        t = obj.read_typetree()
        parent = t["m_Father"]["m_PathID"]
        paths[to_key(obj)] = (t["m_GameObject"]["m_PathID"], parent)

    @lru_cache(None)
    def hierarchy(space, transform_id):
        gid, parent = paths[space, transform_id]
        prefix = hierarchy(space, parent) if (space, parent) in paths else ()
        return prefix + (gos[space, gid].peek_name(),)

    go_paths = {(space, data[0]): hierarchy(space, tid) for (space, tid), data in paths.items()}
    mesh_paths = []
    for obj in objects:
        if obj.type.name not in ("MeshFilter", "SkinnedMeshRenderer"):
            continue
        mesh = obj.read_typetree()
        if mesh["m_Mesh"]["m_PathID"]:
            mesh_paths.append(go_paths[bundles.pointer_key(obj, mesh["m_GameObject"])])
    videos, activations, known = [], [], []
    errors = []

    def walk(owner, ptrs):
        for ptr in ptrs:
            track = bundles.resolve(owner, ptr)
            if track is None:
                continue
            info = track.read_typetree()
            if info["m_Muted"]:
                continue
            yield track, info
            yield from walk(track, info["m_Children"])

    for obj in objects:
        if obj.type.name not in ("MonoBehaviour", "VideoPlayer", "PlayableDirector"):
            continue
        if obj.type.name == "MonoBehaviour":
            script_type = obj.serialized_type.node
            # Unrelated behaviors never need to be loaded (light, physics, etc).
            node_names = {node.m_Name for node in script_type.m_Children} if script_type is not None else set()
            if not node_names & {"_applyTargetAlpha", "captureDisplay", "renderTexture", "_renderTexture"}:
                continue
        try:
            t = obj.read_typetree()
            go = bundles.resolve(obj, t["m_GameObject"])
            if go is None:
                continue
            gpath = go_paths.get(to_key(go))
            if obj.type.name != "PlayableDirector":
                kind = obj.type.name
                if obj.type.name == "MonoBehaviour":
                    kind = "CriManaController" if "_applyTargetAlpha" in t else bundles.script_namespace(obj, t)
                known.append({"kind": kind, "path": gpath, "enabled": bool(t["m_Enabled"]),
                              "serialized_movie": {k: t.get(k) for k in ("moviePath", "_moviePath", "_movieData", "movieData", "m_VideoClip", "m_Url") if k in t}})
                continue
            timeline = bundles.resolve(obj, t["m_PlayableAsset"])
            if timeline is None:
                continue
            timeline_data = timeline.read_typetree()
            bindings = {}
            for b in t["m_SceneBindings"]:
                if b["value"]["m_PathID"] == 0 or not b["key"]["m_PathID"]:
                    continue
                bindings[bundles.pointer_key(obj, b["key"])] = b["value"]
            for track, info in walk(timeline, timeline_data.get("m_Tracks", [])):
                binding = bindings.get(to_key(track))
                if binding is None:
                    continue
                is_mana = {"frameSync", "checkPosWithinClip"} <= info.keys()
                is_activation = "m_PostPlaybackState" in info
                if not (is_mana or is_activation) or not info["m_Clips"]:
                    continue
                try:
                    bound = bundles.resolve(obj, binding)
                    if is_activation and bound.type.name == "GameObject":
                        apath = go_paths.get(to_key(bound))
                        if apath is not None:
                            activations.append({"path": apath, "timeline": timeline_data["m_Name"],
                                                "windows": [[c["m_Start"], c["m_Duration"]] for c in info["m_Clips"]]})
                        continue
                    controller = bound.read_typetree()
                    render = bundles.resolve(bound, controller["target"])
                    vgo = bundles.resolve(render, render.read_typetree()["m_GameObject"])
                    vpath = go_paths.get(to_key(vgo))
                    if vpath is None:
                        raise ValueError("renderer is outside the scene asset")
                    for c in info["m_Clips"]:
                        clip = bundles.resolve(track, c["m_Asset"])
                        data = clip.read_typetree()
                        movie = None
                        unresolved = None
                        if "m_movieData" in data:
                            try:
                                movie = bundles.resolve_movie(clip, data["m_movieData"], c["m_DisplayName"])
                            except LookupError as exc:
                                unresolved = str(exc)
                        videos.append({"path": vpath, "director": gpath, "timeline": timeline_data["m_Name"],
                                       "track": info["m_Name"], "clip": c["m_DisplayName"], "start": c["m_Start"],
                                       "duration": c["m_Duration"], "in": c["m_ClipIn"], "speed": c["m_TimeScale"],
                                       "blend": [c["m_BlendInDuration"], c["m_BlendOutDuration"], data["m_fadeinDuration"], data["m_fadeoutDuration"]],
                                       "fadeInKeys": data["m_fadeinCurve"]["m_Curve"] if data["m_fadeinDuration"] > 0 else [],
                                       "fadeOutKeys": data["m_fadeoutCurve"]["m_Curve"] if data["m_fadeoutDuration"] > 0 else [],
                                       "loop": bool(data["m_loopWithinClip"]), "fps": data["m_movieFrameRate"],
                                       "movieDuration": data["m_clipDuration"], "applyTargetAlpha": bool(controller["_applyTargetAlpha"]),
                                       "asset": None if movie is None else bundles.origin(movie), "unresolved": unresolved,
                                       "file": data.get("m_moviePath", "")})
                except Exception as exc:
                    errors.append(f"{timeline_data['m_Name']}/{info['m_Name']}: {exc}")
        except Exception as exc:
            errors.append(f"{obj.type.name} {obj.path_id}: {exc}")

    result = []
    for stage, kind, addr, root in sorted(descriptors):
        found = {p for p in go_paths.values() if "/".join(p) == root or
                 (not root and p[-1].lower() == stage and stage not in map(str.lower, p[:-1]))}
        if len(found) != 1:
            result.append(dict(stage=stage, bundle=key, kind=kind, address=addr, status="root-unverified", errors=errors))
            continue
        prefix, = found
        capture = [p for p in go_paths.values() if p[:len(prefix)] == prefix and "capturedisplay" in p[-1].lower()]
        result.append(dict(stage=stage, bundle=key, kind=kind, address=addr, root="/".join(prefix),
                           meshSlots=sum(path[:len(prefix)] == prefix for path in mesh_paths),
                           status="audited" if not errors else "partial",
                           movie=[item for item in videos if tuple(item["path"][:len(prefix)]) == prefix],
                           outsideMovies=[item for item in videos if tuple(item["path"][:len(prefix)]) != prefix],
                           activation=[item for item in activations if tuple(item["path"][:len(prefix)]) == prefix],
                           outsideActivation=[item for item in activations if item["path"][0] == prefix[0] and tuple(item["path"][:len(prefix)]) != prefix],
                           controllers=[item for item in known if item["path"] and tuple(item["path"][:len(prefix)]) == prefix],
                           capture=capture, errors=errors))
    return result


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("output", type=Path)
    cli.add_argument("--all-mv", action="store_true")
    cli.add_argument("--only", nargs="*")
    cli.add_argument("--header-index", type=Path)
    args = cli.parse_args()
    aliases = defaultdict(list)
    index = defaultdict(set)
    for key, name, cabs, *_ in table(DATA / "prism_game_bundle_aliases.tsv"):
        aliases[key].append(name)
        for cab in cabs.split(','):
            index[cab].add(name)
    if args.header_index:
        for item in json.loads(args.header_index.read_text(encoding="utf-8")):
            for name in item["nodes"]:
                index[name].add(item["file"])
    deps = json.loads((DATA / "prism_dep_map.json").read_bytes())
    for row in table(DATA / "prism_game_dependency_additions.tsv"):
        if row[0] != "bundle":
            deps.setdefault(row[0], []).append(row[1])
    catalog, media = sources(args.all_mv)
    results = []
    for i, (key, entries) in enumerate(sorted(catalog.items()), 1):
        if args.only and key not in args.only:
            continue
        try:
            results.extend(inspect(GameBundles(ROOTS, deps, aliases, media, index), key, entries))
        except Exception as exc:
            results.extend(dict(stage=stage, bundle=key, kind=kind, address=addr, status="failed", errors=[str(exc)])
                           for stage, kind, addr, _ in entries)
        if i % 50 == 0:
            print(f"stage-video audit {i}/{len(catalog)}", flush=True)
    args.output.write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
    print(Counter(r["status"] for r in results), "scenes with stage movies", sum(bool(r.get("movie")) for r in results))


if __name__ == "__main__":
    main()

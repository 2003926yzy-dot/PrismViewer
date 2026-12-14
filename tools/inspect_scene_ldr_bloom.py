"""Read-only inventory of game LDR Bloom and SoftOverlay references; does not evaluate Timeline."""

import argparse
import hashlib
import json
import os
from pathlib import Path

import UnityPy


DATA = Path(__file__).resolve().parents[1] / "Assets/StreamingAssets/PrismData"
URP_SHADER_NAMES = {
    "Hidden/PostProcess/LdrBloom",
    "Hidden/Universal Render Pipeline/Bloom",
    "Hidden/Universal Render Pipeline/UberPost",
    "Hidden/Universal Render Pipeline/SoftOverlay",
}


class Bundles:
    def __init__(self, cache, dependencies):
        self.cache = cache
        self.dependencies = dependencies
        self.aliases = {}
        for line in (DATA / "prism_game_bundle_aliases.tsv").read_text(encoding="utf-8-sig").splitlines():
            if not line or line.startswith("#"):
                continue
            source, alias, _ = line.split("\t", 2)
            self.aliases.setdefault(source, []).append(alias)
        self.files = {}
        self.sources = {}
        self.loaded = {}
        self.missing = []

    def load(self, key):
        if key in self.loaded:
            return self.loaded[key]
        for candidate in [key, *self.aliases.get(key, [])]:
            path = self.cache / candidate[:2] / candidate
            if path.is_file():
                data = path.read_bytes()
                env = UnityPy.load(data[4:] if data[4:11] == b"UnityFS" else data)
                bundle = next(iter(env.files.values()))
                for name, asset_file in bundle.files.items():
                    if hasattr(asset_file, "objects"):
                        self.files.setdefault(name, asset_file)
                        self.sources.setdefault(name, key)
                self.loaded[key] = env
                return env
        self.missing.append(key)
        self.loaded[key] = None
        return None

    def resolve(self, owner, pointer):
        path_id = pointer["m_PathID"]
        if path_id == 0:
            return None
        file_id = pointer["m_FileID"]
        asset_file = owner.assets_file
        if file_id:
            name = asset_file.externals[file_id - 1].path.rsplit("/", 1)[-1]
            if name not in self.files:
                for key in self.dependencies.get(self.sources[asset_file.name], []):
                    self.load(key)
                    if name in self.files:
                        break
            if name not in self.files:
                raise LookupError(f"Unresolved CAB {name}, PathID {path_id}")
            asset_file = self.files[name]
        if path_id not in asset_file.objects:
            raise LookupError(f"Unresolved PathID {path_id} in {asset_file.name}")
        return asset_file.objects[path_id]

    def origin(self, obj):
        name = obj.assets_file.name
        return {"bundle": self.sources[name], "cab": name, "path_id": obj.path_id}

    def script_namespace(self, obj, tree):
        script = self.resolve(obj, tree["m_Script"])
        return script.read().m_Namespace


def inspect_profile(bundles, volume, tree):
    obj = bundles.resolve(volume, tree["sharedProfile"])
    if obj is None:
        return None
    profile = obj.read_typetree()
    if "components" not in profile:
        raise ValueError(f"URP Volume references incompatible profile: {bundles.origin(obj)}")
    components = [bundles.resolve(obj, ptr) for ptr in profile["components"]]
    result = {"name": profile["m_Name"], **bundles.origin(obj), "components": [],
              "ldr_bloom": [], "soft_overlay": [], "depth_of_field": []}
    for component in components:
        if component is None:
            continue
        settings = component.read_typetree()
        result["components"].append(settings["m_Name"])
        if settings["m_Name"] == "SoftOverlay":
            result["soft_overlay"].append({**bundles.origin(component), "settings": {
                k: settings[k] for k in ("active", "downSampleLevel", "weight", "scalingWeight", "diffusion")
            }})
        if settings["m_Name"] == "DepthOfField":
            result["depth_of_field"].append({**bundles.origin(component), "settings": {
                k: v for k, v in settings.items() if k not in {"m_GameObject", "m_Script", "m_Enabled"}
            }})
        if "softKnee" not in settings or "downSampleLevel" not in settings:
            continue
        if bundles.script_namespace(component, settings) != "UnityEngine.Rendering.Universal":
            raise ValueError(f"Unexpected custom bloom component: {bundles.origin(component)}")
        clean = {k: v for k, v in settings.items() if k not in {"m_GameObject", "m_Script", "m_Enabled"}}
        dirt = bundles.resolve(component, clean["dirtTexture"]["m_Value"])
        result["ldr_bloom"].append({
            **bundles.origin(component), "settings": clean,
            "dirt_texture": None if dirt is None else {"name": dirt.read().m_Name, **bundles.origin(dirt)},
        })
    return result


def inspect_timeline(bundles, obj, tree):
    timeline = bundles.resolve(obj, tree["m_PlayableAsset"])
    if timeline is None:
        return None
    root = timeline.read_typetree()
    result = {"name": root["m_Name"], **bundles.origin(timeline),
              "ldr_bloom_tracks": [], "soft_overlay_tracks": []}

    def visit(owner, pointers, group, muted):
        for ptr in pointers:
            track = bundles.resolve(owner, ptr)
            if track is None:
                continue
            t = track.read_typetree()
            chain = [*group, t["m_Name"]]
            track_muted = muted or bool(t["m_Muted"])
            clips = {"ldr_bloom_tracks": [], "soft_overlay_tracks": []}
            for c in t["m_Clips"]:
                clip = bundles.resolve(track, c["m_Asset"])
                if clip is None:
                    continue
                settings = clip.read_typetree()
                behaviour = settings.get("behaviour")
                if not isinstance(behaviour, dict):
                    continue
                if {"softKnee", "diffusion"} <= behaviour.keys():
                    effect = "ldr_bloom_tracks"
                elif {"weight", "scalingWeight", "diffusion"} <= behaviour.keys():
                    effect = "soft_overlay_tracks"
                else:
                    continue
                clips[effect].append({
                    **bundles.origin(clip), "namespace": bundles.script_namespace(clip, settings),
                    "start": c["m_Start"], "duration": c["m_Duration"], "clip_in": c["m_ClipIn"],
                    "time_scale": c["m_TimeScale"], "behaviour": behaviour,
                })
            for effect, matches in clips.items():
                if matches:
                    result[effect].append({
                        **bundles.origin(track), "path": chain, "muted": track_muted, "clips": matches,
                    })
            visit(track, t["m_Children"], chain, track_muted)

    visit(timeline, root["m_Tracks"], [], False)
    return result


def inspect_scene(cache, key, deps):
    bundles = Bundles(cache, deps)
    env = bundles.load(key)
    if env is None:
        raise FileNotFoundError(f"Scene {key} is not in {cache}")
    for dependency in deps[key]:
        bundles.load(dependency)
    result = {"scene": key, "missing_dependency_bundles": bundles.missing,
              "live_settings": [], "cameras": [], "urp_volumes": [], "timelines": []}
    for obj in env.objects:
        if obj.type.name not in {"MonoBehaviour", "PlayableDirector"}:
            continue
        tree = obj.read_typetree()
        if obj.type.name == "PlayableDirector":
            timeline = inspect_timeline(bundles, obj, tree)
            if timeline is not None:
                result["timelines"].append(timeline)
            continue
        fields = {"usePPV2", "m_RenderPostProcessing", "m_IsGlobal"} & tree.keys()
        if not fields:
            continue
        game_object = bundles.resolve(obj, tree["m_GameObject"])
        record = {"object": game_object.read().m_Name, "path_id": obj.path_id, "enabled": bool(tree["m_Enabled"])}
        if "usePPV2" in fields:
            result["live_settings"].append({**record, "use_ppv2": bool(tree["usePPV2"])})
        if "m_RenderPostProcessing" in fields:
            result["cameras"].append({**record, "post_process": bool(tree["m_RenderPostProcessing"])})
        if "m_IsGlobal" in fields:
            profile = inspect_profile(bundles, obj, tree)
            result["urp_volumes"].append({**record, "global": bool(tree["m_IsGlobal"]),
                                          "priority": tree["priority"], "weight": tree["weight"], "profile": profile})
    return result


def inspect_shader_library(path):
    shaders = []
    for obj in UnityPy.load(str(path)).objects:
        if obj.type.name != "Shader":
            continue
        shader = obj.read()
        parsed = shader.m_ParsedForm
        if parsed is None or parsed.m_Name not in URP_SHADER_NAMES:
            continue
        shaders.append({"path_id": obj.path_id, "name": parsed.m_Name, "platforms": list(shader.platforms),
                        "passes": [[p.m_State.m_Name for p in s.m_Passes] for s in parsed.m_SubShaders],
                        "custom_keywords": [k for k in parsed.m_KeywordNames
                                            if k in {"_LDR_BLOOM_LOW", "_HDR_OVERLAY"}]})
    return {"file": path.name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest(), "shaders": shaders}


def main():
    home = Path(os.environ["LOCALAPPDATA"]).parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scene", nargs="+", help="scene bundle hashes from the Viewer catalog")
    parser.add_argument("--cache", type=Path, default=home / "LocalLow/BNE/imasscprism/D")
    parser.add_argument("--shader-library", type=Path, required=True, help="game's globalgamemanagers.assets")
    args = parser.parse_args()
    deps = json.loads((DATA / "prism_dep_map.json").read_text(encoding="utf-8-sig"))
    print(json.dumps({"shader_library": inspect_shader_library(args.shader_library),
                      "scenes": [inspect_scene(args.cache, key, deps) for key in args.scene]},
                     ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()

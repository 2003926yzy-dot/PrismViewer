"""Build the Windows playback stream from verified C: game TextAssets.

Requires UnityPy, WannaCRI and FFmpeg/libx264. No game files are written.
The edit below is the original FuySOS timeline at 30 fps; uncovered spans
are never presented on the movie surfaces in PrismViewer.
"""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from inspect_scene_ldr_bloom import Bundles, DATA
from wannacri.usm import Usm


ASSETS = {
    "in": ("4NHBOEZJ54DFIPYC25VABG6Z6A", "54a22e1ddfcc277c1d37faf2b74d41bb522814609c5ec0b71bf1320db4fc56cd"),
    "loop": ("ES7MIX2QV5CYPRFKG7IV4JW7F4", "4f22671ba3a3f3e0354fa5c2f4c809323db63c6745ddfb48c7e0f4b9d52f97c4"),
    "fade": ("QVYNZ4U726DRMCA6NE7SUQ4T2Q", "9d461a434352fae3def9cd858837d0eec5649a3c1a8a66cc5b81a9405cd2dc54"),
    "out": ("N2X2NTL5PZMDTAG5WRYWHJHJIE", "4fd9e5b9228ea63fa68b908e04c043f2712bcfdd63ec0c32eb8989d8096ee630"),
}
EDIT = [(0, 548, None), (548, 668, "in"), (668, 1896, "loop"),
        (1896, 1926, "fade"), (1926, 2310, None), (2310, 2430, "in"),
        (2430, 3615, "loop"), (3615, 3705, "out")]
SCENE = "DXM62EGETS35NLXLNVAADZWKAM"
SOURCE_COUNTS = {"in": 120, "loop": 120, "fade": 30, "out": 90}


def verify_spotlights(bundles, director, director_data, track, track_data):
    """Check the two PRISM-only markers baked into the Viewer spotlight clock."""
    def component(owner, pointer):
        return bundles.resolve(owner, pointer)

    def script_name(owner, data):
        return component(owner, data["m_Script"]).read().m_ClassName

    def children(transform):
        return [component(transform, ptr) for ptr in transform.read_typetree()["m_Children"]]

    def game_object(transform):
        return component(transform, transform.read_typetree()["m_GameObject"])

    bindings = director_data["m_SceneBindings"]
    record, = (item for item in bindings if component(director, item["key"]) == track)
    player = component(director, record["value"])
    player_data = player.read_typetree()
    root = component(player, player_data["m_GameObject"])
    if (script_name(player, player_data), root.read().m_Name, player_data["IsShowAlwayTrackEffect"]) != (
            "EffectPlayer", "EffectPlayer", 1):
        raise ValueError("SOS spotlight track no longer binds the enabled always-on effect player")
    def components(go):
        return [component(go, item["component"]) for item in go.read_typetree()["m_Component"]]

    root_transform, = (obj for obj in components(root) if obj.type.name == "Transform")
    group, = (child for child in children(root_transform) if game_object(child).read().m_Name == "Effect_019")
    expected = {
        "ef_Lv_019_Light_Spot_A01_OnLoopOff_000": (1 / 60, 548 / 30),
        "ef_Lv_019_Light_Spot_A01_OnLoopOff_001": (63.2, 414 / 30),
    }
    markers = [component(track, ptr) for ptr in track_data["m_Markers"]["m_Objects"]]
    seen = set()
    for marker in markers:
        data = marker.read_typetree()
        name = data["_effectName"]
        if name in seen or name not in expected:
            raise ValueError(f"Unexpected SOS spotlight: {name}")
        start, duration = expected[name]
        if (script_name(marker, data), data["_index"], data["_value"], data["m_Time"]) != (
                "EffectPlayMarker", 0, "", start):
            raise ValueError(f"Unexpected SOS spotlight marker: {data}")
        effect, = (game_object(child) for child in children(group) if game_object(child).read().m_Name == name)
        controller, = (obj for obj in components(effect) if obj.type.name == "MonoBehaviour" and
                       script_name(obj, obj.read_typetree()) == "EffectController")
        if effect.read_typetree()["m_IsActive"] or not math.isclose(controller.read_typetree()["_lifeTime"],
                                                                  duration, abs_tol=.0001):
            raise ValueError(f"Unexpected SOS spotlight lifetime or activation: {name}")
        seen.add(name)
    if seen != set(expected):
        raise ValueError(f"Missing SOS spotlights: {set(expected) - seen}")
    print(f"Verified {len(seen)} authored spotlight markers and lifetimes in {SCENE}", flush=True)


def verify_timeline(bundles):
    def frame(seconds):
        value = seconds * 30
        if not math.isclose(value, round(value), abs_tol=.0001):
            raise ValueError(f"Timeline boundary no longer lands on a video frame: {seconds}")
        return round(value)

    def tracks(obj):
        tree = obj.read_typetree()
        yield obj, tree
        for ptr in tree.get("m_Tracks", []) + tree.get("m_Children", []):
            yield from tracks(bundles.resolve(obj, ptr))

    scene = bundles.load(SCENE)
    if scene is None:
        raise FileNotFoundError("Original SOS MV scene is absent")
    director, = (obj for obj in scene.objects if obj.type.name == "PlayableDirector")
    director_data = director.read_typetree()
    timeline = bundles.resolve(director, director_data["m_PlayableAsset"])
    if timeline.read_typetree()["m_Name"] != "FuySOS":
        raise ValueError("SOS scene has a different Timeline")
    all_tracks = list(tracks(timeline))
    spot_track, = (item for item in all_tracks if item[1]["m_Name"] == "Effect Always Track")
    verify_spotlights(bundles, director, director_data, *spot_track)
    verified = []
    for owner, track in all_tracks:
        if track["m_Name"] not in ("Cri Mana Track", "Cri Mana Track (1)"):
            continue
        surface = "B" if track["m_Name"].endswith(" (1)") else "A"
        binding, = (item for item in director_data["m_SceneBindings"]
                    if bundles.resolve(director, item["key"]) == owner)
        controller = bundles.resolve(director, binding["value"])
        controller_data = controller.read_typetree()
        go = bundles.resolve(controller, controller_data["m_GameObject"])
        renderer = bundles.resolve(controller, controller_data["target"])
        if (go.read().m_Name != "MONITOR_Movie_" + surface or renderer.type.name != "MeshRenderer"
                or bundles.resolve(renderer, renderer.read_typetree()["m_GameObject"]) != go
                or controller_data["_applyTargetAlpha"]):
            raise ValueError(f"Wrong stage mesh for movie surface {surface}")
        for clip in track["m_Clips"]:
            asset = bundles.resolve(owner, clip["m_Asset"])
            data = asset.read_typetree()
            movie = bundles.resolve(asset, data["m_movieData"])
            key, = [key for key in ASSETS if movie.read().m_Name.lower() == f"fuysos_{key}_re"]
            loop = key == "loop"
            if (bundles.origin(movie)["bundle"] != ASSETS[key][0]
                    or (surface == "B") != loop
                    or bool(data["m_loopWithinClip"]) != loop
                    or (clip["m_ClipIn"], clip["m_TimeScale"], clip["m_BlendInDuration"], clip["m_BlendOutDuration"]) != (0, 1, 0, 0)
                    or (data["m_fadeinDuration"], data["m_fadeoutDuration"], data["m_movieFrameRate"]) != (0, 0, 30)):
                raise ValueError(f"Unexpected game Timeline binding or clip settings: {clip['m_DisplayName']}")
            start, end = frame(clip["m_Start"]), frame(clip["m_Start"] + clip["m_Duration"])
            count = frame(data["m_clipDuration"])
            if count != SOURCE_COUNTS[key] or (key == "out" and end != 3926):
                raise ValueError(f"Unexpected game Timeline length: {clip['m_DisplayName']}")
            verified.append((start, end if loop else min(end, start + count), key))
    if sorted(verified) != [piece for piece in EDIT if piece[2] is not None]:
        raise ValueError(f"SOS movie cuts changed: {sorted(verified)}")
    print(f"Verified {len(verified)} authored movie cuts in {SCENE}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    downloads = Path(os.environ["LOCALAPPDATA"]).parent / "LocalLow/BNE/imasscprism/D"
    parser.add_argument("--cache", type=Path, default=downloads)
    parser.add_argument("--ffmpeg", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    dependencies = json.loads((DATA / "prism_dep_map.json").read_text(encoding="utf-8-sig"))
    bundles = Bundles(args.cache, dependencies)
    with tempfile.TemporaryDirectory(prefix="prism-sos-") as tmp:
        work = Path(tmp)
        inputs = []
        filters = []
        for index, (name, (bundle, sha)) in enumerate(ASSETS.items()):
            env = bundles.load(bundle)
            if env is None:
                raise FileNotFoundError(f"Missing source bundle {bundle} in {args.cache}")
            candidates = [obj.read() for obj in env.objects if obj.type.name == "TextAsset"]
            asset, = (obj for obj in candidates if obj.m_Name.lower() == f"fuysos_{name}_re")
            data = asset.m_Script
            if isinstance(data, str):
                data = data.encode("utf-8", "surrogateescape")
            if not data.startswith(b"CRID") or hashlib.sha256(data).hexdigest() != sha:
                raise ValueError(f"Source movie changed: {asset.m_Name}/{bundle}")
            usm_path = work / f"{name}.usm"
            usm_path.write_bytes(data)
            usm = Usm.open(usm_path)
            paths, audio = usm.demux(tmp, folder_name=name)
            path, = paths
            if audio or usm.alphas:
                raise ValueError(f"Unexpected audio or alpha stream: {asset.m_Name}")
            with open(path, "rb") as demuxed:
                ivf = demuxed.read(32)
            width, height = int.from_bytes(ivf[12:14], "little"), int.from_bytes(ivf[14:16], "little")
            fps_num = int.from_bytes(ivf[16:20], "little")
            fps_den = int.from_bytes(ivf[20:24], "little")
            source_frames = int.from_bytes(ivf[24:28], "little")
            if ivf[:12] != b"DKIF\x00\x00\x20\x00VP90" or (width, height) != (1536, 936) or \
                    fps_den == 0 or fps_num != 30 * fps_den or source_frames != SOURCE_COUNTS[name]:
                raise ValueError(f"Unexpected IVF stream in {asset.m_Name}: {ivf.hex()}")
            print(f"{asset.m_Name}: {ivf[8:12].decode('ascii')} {width}x{height} source={sha}", flush=True)
            inputs += ["-threads", "2", "-i", path]
            uses = [i for i, (_, _, piece) in enumerate(EDIT) if piece == name]
            labels = "".join(f"[v{i}]" for i in uses)
            fps_chain = f"[{index}:v]fps=30,setsar=1,format=yuv420p"
            filters.append(fps_chain + (f",split={len(uses)}" if len(uses) > 1 else "") + labels)
        verify_timeline(bundles)
        for i, (start, end, name) in enumerate(EDIT):
            if name is None:
                source = "color=c=black:s=1536x936:r=30"
            else:
                source = f"[v{i}]" + ("loop=loop=-1:size=120:start=0," if name == "loop" else "")
            separator = "," if name is None else ""
            filters.append(f"{source}{separator}trim=end_frame={end - start},setpts=N/(30*TB)[t{i}]")
        filters.append("".join(f"[t{i}]" for i in range(len(EDIT))) + f"concat=n={len(EDIT)}:v=1:a=0[v]")
        graph = work / "edit.txt"
        graph.write_text(";\n".join(filters), encoding="ascii")
        encoded = work / "sos-stage-screen.mp4"
        subprocess.run([args.ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-filter_complex_threads", "2",
                        *inputs, "-filter_complex_script", str(graph), "-map", "[v]", "-an", "-c:v", "libx264",
                        "-preset", "fast", "-crf", "18", "-threads", "2", "-g", "60", "-pix_fmt", "yuv420p",
                        "-profile:v", "baseline", "-level:v", "4.1", "-bf", "0", "-color_range", "tv",
                        "-colorspace", "smpte170m", "-color_primaries", "smpte170m", "-color_trc", "smpte170m",
                        "-r", "30", "-video_track_timescale", "30000", "-movflags", "+faststart", str(encoded)], check=True)
        verified = subprocess.run([args.ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-i", str(encoded),
                                   "-map", "0:v:0", "-progress", "pipe:1", "-f", "null", "-"],
                                  capture_output=True, text=True, check=True)
        frame = int([line for line in verified.stdout.splitlines() if line.startswith("frame=")][-1][6:])
        if frame != EDIT[-1][1]:
            raise ValueError(f"Invalid assembled video: {frame} frames, expected {EDIT[-1][1]}")
        args.output.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(encoded, args.output)
        print(f"Verified {frame} frames: {args.output} ({args.output.stat().st_size} bytes)")


if __name__ == "__main__":
    main()

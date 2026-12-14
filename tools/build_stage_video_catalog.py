"""Convert authored opaque stage-screen movies and build a PrismViewer playlist catalog."""
import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from audit_stage_video_catalog import GameBundles, DATA, ROOTS, table
from wannacri.usm import Usm


SOS = "DXM62EGETS35NLXLNVAADZWKAM"
COLOR_PATTERN = re.compile(r"color_range:(\w+) color_space:(\w+) color_primaries:(\w+) color_trc:(\w+)")
SOURCES = {"smpte170m", "bt709", "bt470bg", "bt2020nc"}


def convert(movie, ffmpeg, output, aliases):
    asset = movie["asset"]
    b = GameBundles(ROOTS, {}, aliases, {}, {})
    if b.load(asset["bundle"]) is None:
        raise FileNotFoundError(asset["bundle"])
    obj = b.files[asset["cab"]].objects[asset["path_id"]]
    if obj.type.name != "TextAsset":
        raise ValueError("Not a CRI movie TextAsset: " + obj.type.name)
    data = obj.read().m_Script
    if isinstance(data, str):
        data = data.encode("utf-8", "surrogateescape")
    if not data.startswith(b"CRID"):
        raise ValueError("Not a CRI USM stream")
    identity = hashlib.sha256(data).hexdigest()
    filename = identity + ".mp4"
    target = output / filename
    meta = output / (identity + ".json")
    if target.is_file() and meta.is_file():
        return json.loads(meta.read_text(encoding="utf-8"))

    with tempfile.TemporaryDirectory(prefix="prism-stage-", ignore_cleanup_errors=True) as tmp:
        folder = Path(tmp)
        usm_path = folder / "source.usm"
        usm_path.write_bytes(data)
        usm = Usm.open(usm_path, encoding="cp932")
        try:
            if usm.alphas or movie["applyTargetAlpha"]:
                raise ValueError("Explicit alpha video cannot be represented by H.264 RGB")
            paths, _ = usm.demux(tmp, folder_name="source", save_audio=False, save_alpha=False)
        finally:
            del usm
        demuxed, = map(Path, paths)
        source = folder / ("demuxed" + demuxed.suffix)
        demuxed.rename(source)
        with source.open("rb") as stream:
            header = stream.read(32)
        common = [ffmpeg, "-nostdin", "-threads", "1", "-hide_banner", "-i", str(source)]
        probe = subprocess.run([*common, "-frames:v", "1", "-vf", "showinfo", "-f", "null", "-"],
                               capture_output=True, text=True, check=True)
        color = COLOR_PATTERN.search(probe.stderr)
        if not color:
            raise ValueError("Cannot inspect source video color metadata")
        sample_range, matrix, primaries, transfer = color.groups()
        color_flags = []
        if sample_range in {"tv", "pc"} and matrix in SOURCES:
            matrix_default = "bt2020" if matrix == "bt2020nc" else matrix
            if primaries == "unknown":
                primaries = matrix_default
            if transfer == "unknown":
                transfer = "bt2020-10" if matrix == "bt2020nc" else "gamma28" if matrix == "bt470bg" else matrix
            color_flags = ["-color_range", sample_range, "-colorspace", matrix, "-color_primaries", primaries, "-color_trc", transfer]
        elif color.groups() != ("unknown",) * 4 or "Video: h264" not in probe.stderr:
            raise ValueError(f"Unsupported source color metadata: {color.groups()}")
        # Some authored H.264 sources intentionally have no color description;
        # preserve that absence instead of labeling the source BT.601 or BT.709.
        mp4 = folder / filename
        result = subprocess.run([ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "1", "-fflags", "+genpts", "-i", str(source),
                                 "-map", "0:v:0", "-an", "-c:v", "libx264", "-threads", "1", "-preset", "veryfast", "-crf", "19",
                                 "-profile:v", "baseline", "-bf", "0", "-pix_fmt", "yuv420p", "-g", "30",
                                 *color_flags,
                                 "-video_track_timescale", "30000", "-movflags", "+faststart", "-progress", "pipe:1", str(mp4)],
                                capture_output=True, text=True, check=True)
        frames = int([line for line in result.stdout.splitlines() if line.startswith("frame=")][-1][6:])
        seconds = frames / movie["fps"]
        ivf_frames = int.from_bytes(header[24:28], "little") if header.startswith(b"DKIF\x00\x00\x20\x00") else None
        if ivf_frames not in (None, 0, frames):
            raise ValueError(f"Source IVF declares {ivf_frames} frames, decoded {frames}")
        if not math.isclose(seconds, movie["movieDuration"], abs_tol=.05):
            # Some clips retain editor metadata from their prior media file.
            # Accept an exact non-looping edit only when all three independent
            # measurements agree: the IVF header, decoded output and edit span.
            if movie["loop"] or ivf_frames != frames or not math.isclose(seconds, movie["duration"], abs_tol=.0001):
                raise ValueError(f"Decoded {frames} frames disagree with {movie['movieDuration']} s in the Timeline")
            print(f"{movie['clip']}: confirmed {frames} source frames match the edit cut; stale editor duration {movie['movieDuration']} s", flush=True)
        props = {"file": filename, "frames": frames, "fps": movie["fps"], "sha256": identity}
        shutil.copyfile(mp4, target)
        meta.write_text(json.dumps(props), encoding="utf-8")
        return props


def make_record(row, clips, unresolved):
    root = row.get("root", "")
    prefix = root.split('/') if root else []
    branches = {}

    def runtime_path(source):
        if source[:len(prefix)] == prefix and len(source) > len(prefix):
            return '/'.join(source[len(prefix):])
        if len(prefix) < 2 or len(source) < 3 or source[0] != prefix[0]:
            return None
        n = next((i for i, (stage_part, screen_part) in enumerate(zip(prefix, source)) if stage_part != screen_part), None)
        if n is None or n + 1 >= len(source):
            return None
        base = '/'.join(source[:n + 1])
        return '/'.join([branches.setdefault(base, f"__PrismExternalScreen{len(branches)}"), *source[n + 1:]])

    installed = []
    for c, props in clips:
        if (c["speed"], c["in"]) != (1, 0) or any(v > 0 for v in c["blend"][:2]):
            unresolved.append(c["clip"] + ": 时间伸缩或交叉淡化尚未接入")
            continue
        fade_in, fade_out = c["blend"][2:]
        in_keys, out_keys = c.get("fadeInKeys", []), c.get("fadeOutKeys", [])
        if fade_in > 0 and not in_keys or fade_out > 0 and not out_keys:
            unresolved.append(c["clip"] + ": 缺少原淡化曲线")
            continue
        path = runtime_path(c["path"])
        if not path:
            unresolved.append(c["clip"] + ": 原屏幕与 MV 舞台不在同一个场景根节点")
            continue
        stop = c["start"] + (c["duration"] if c["loop"] else min(c["duration"], props["frames"] / props["fps"]))
        installed.append(dict(path=path, title=c["clip"], file=props["file"],
                              start=c["start"], end=stop, loop=c["loop"], frames=props["frames"], fps=props["fps"],
                              authoredEnd=c["start"]+c["duration"], fadeIn=fade_in, fadeOut=fade_out,
                              fadeInKeys=in_keys, fadeOutKeys=out_keys))
    installed.sort(key=lambda clip: (clip["start"], clip["path"]))
    last = {}
    for c in installed:
        previous = last.get(c["path"])
        if previous and previous["end"] > c["start"]:
            if previous["end"] - c["start"] > .0001:
                unresolved.append(c["title"] + ": 同一屏幕的片段交叠")
            else:
                previous["end"] = c["start"]
        last[c["path"]] = c
    groups = {tuple(c["path"][:-1]) for c, _ in clips}
    in_use = {tuple(c["path"]) for c, _ in clips}
    timeline = {c["timeline"] for c, _ in clips}
    panels = []
    for activation in row.get("activation", []) + row.get("outsideActivation", []):
        path = tuple(activation["path"])
        if path in in_use or path[:-1] not in groups or activation["timeline"] not in timeline:
            continue
        p = runtime_path(list(path))
        if not p:
            unresolved.append("屏幕激活目标无法映射：" + '/'.join(path))
            continue
        panels.append(dict(path=p, windows=[dict(start=a, end=a+b) for a,b in activation["windows"]],
                           live=any(s in path[-1].lower() for s in ("live", "capture", "rendertexture"))))
    if len(timeline) > 1:
        unresolved.append("同一舞台引用多个时钟，未合并")
    state = ("verified" if not unresolved else "partial") if installed else "unavailable"
    return dict(stage=row["stage"], address=row["address"], bundle=row["bundle"], root=root,
                meshes=row.get("meshSlots", 0), state=state, issue="；".join(unresolved), clips=installed, panels=panels,
                external=[dict(path=path, child=child) for path, child in branches.items()])


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("audit", type=Path)
    cli.add_argument("--ffmpeg", required=True)
    cli.add_argument("--output", required=True, type=Path)
    args = cli.parse_args()
    aliases = defaultdict(list)
    for a, b, *_ in table(DATA / "prism_game_bundle_aliases.tsv"):
        aliases[a].append(b)
    rows = json.loads(args.audit.read_text(encoding="utf-8"))
    media_dir = args.output / "StageVideo"
    media_dir.mkdir(parents=True, exist_ok=True)
    records, cached, issues = [], {}, {}
    for row in rows:
        movies = row.get("movie", []) + row.get("outsideMovies", [])
        if row["bundle"] == SOS or row["kind"] != "unity" or not movies:
            continue
        pairs, errors = [], []
        for movie in movies:
            if movie["asset"] is None:
                errors.append(f'{movie["clip"]}: 本地视频引用未解析')
                continue
            ident = tuple(movie["asset"].values())
            if ident not in cached and ident not in issues:
                try:
                    cached[ident] = convert(movie, args.ffmpeg, media_dir, aliases)
                except Exception as exc:
                    reason = exc.stderr if isinstance(exc, subprocess.CalledProcessError) and exc.stderr else str(exc)
                    issues[ident] = reason.replace('\n', ' ')[:180]
                print(f'{len(cached)} ready, {len(issues)} issues: {movie["clip"]} {issues.get(ident, "OK")}', flush=True)
            if ident in cached:
                pairs.append((movie, cached[ident]))
            else:
                errors.append(f'{movie["clip"]}: {issues[ident]}')
        records.append(make_record(row, pairs, errors))
    (args.output / "prism_stage_video_catalog.json").write_text(json.dumps({"stages": records}, ensure_ascii=False, indent=2), encoding="utf-8")
    print(Counter(r["state"] for r in records), f"unique clips encoded: {len(cached)}")


if __name__ == "__main__":
    main()

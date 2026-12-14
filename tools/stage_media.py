"""Private worker for PrismViewer. All filenames are relative to a fresh job directory."""
import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys
import threading

from wannacri.usm import Usm

# 30 fps edit from the verified original SOS screen timeline. A/B visibility
# is driven by PrismSosStageVideo, including both spans without movie content.
EDIT = [(0, 548, None), (548, 668, 0), (668, 1896, 1), (1896, 1926, 2),
        (1926, 2310, None), (2310, 2430, 0), (2430, 3615, 1), (3615, 3705, 3)]
CANCELLED = threading.Event()


def watch_parent():
    # PrismViewer closes the pipe on cancellation or exit.
    os.read(0, 1)
    CANCELLED.set()


def run(ffmpeg, args):
    cmd = [ffmpeg, "-hide_banner", "-nostdin", "-xerror", *args]
    with subprocess.Popen(cmd, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW) as proc:
        while True:
            if CANCELLED.is_set():
                proc.kill()
                proc.communicate()
                raise InterruptedError("Video preparation cancelled")
            try:
                stdout, stderr = proc.communicate(timeout=.25)
                break
            except subprocess.TimeoutExpired:
                continue
        if proc.returncode:
            raise RuntimeError(stderr.decode("utf-8", "replace")[-900:])
        return stdout.decode("ascii", "replace"), stderr.decode("utf-8", "replace")


def demux(i, digest):
    path = Path(f"{i}.usm")
    with path.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest() != digest:
            raise ValueError(f"Game movie {i + 1} does not match the installed catalog")
    usm = Usm.open(path, encoding="cp932")
    if len(usm.videos) != 1 or usm.alphas:
        raise ValueError("Expected one opaque stage movie")
    # Never write to a name from the USM container.
    video = Path(f"{i}.video")
    with video.open("xb") as out:
        for packet in usm.videos[0].stream():
            out.write(packet[0] if isinstance(packet, tuple) else packet)
    return video


def encode(ffmpeg, inputs, i, frames, color, extra=()):
    stdout, _ = run(ffmpeg, ["-loglevel", "error", *inputs, "-an", "-c:v", "libx264",
                            "-threads", "4", "-preset", "veryfast", "-crf", "19",
                            "-profile:v", "baseline", "-bf", "0", "-pix_fmt", "yuv420p",
                            "-g", "30", *color, *extra, "-video_track_timescale", "30000",
                            "-movflags", "+faststart", "-progress", "pipe:1", f"{i}.mp4"])
    counts = re.findall(r"^frame=(\d+)", stdout, re.M)
    if not counts or int(counts[-1]) != frames:
        raise ValueError(f"Movie {i + 1} expected {frames} frames, got {counts[-1:]}")


def convert(ffmpeg, i, video, frames):
    inputs = ["-threads", "2", "-fflags", "+genpts", "-i", str(video)]
    _, probe = run(ffmpeg, [*inputs, "-frames:v", "1", "-vf", "showinfo", "-f", "null", "-"])
    color = re.search(r"color_range:(\w+) color_space:(\w+) color_primaries:(\w+) color_trc:(\w+)", probe)
    if not color:
        raise ValueError("Missing video color information")
    levels, matrix, primaries, transfer = color.groups()
    flags = []
    if levels in {"tv", "pc"} and matrix in {"smpte170m", "bt709", "bt470bg", "bt2020nc"}:
        if primaries == "unknown":
            primaries = "bt2020" if matrix == "bt2020nc" else matrix
        if transfer == "unknown":
            transfer = {"bt2020nc": "bt2020-10", "bt470bg": "gamma28"}.get(matrix, matrix)
        flags = ["-color_range", levels, "-colorspace", matrix, "-color_primaries", primaries, "-color_trc", transfer]
    elif color.groups() != ("unknown",) * 4 or "Video: h264" not in probe:
        raise ValueError(f"Unsupported source video color: {color.groups()}")
    encode(ffmpeg, [*inputs, "-map", "0:v:0"], i, frames, flags)


def assemble_sos(ffmpeg, videos):
    inputs = ["-filter_complex_threads", "2"]
    graph = []
    for index, video in enumerate(videos):
        inputs += ["-threads", "2", "-i", str(video)]
        uses = [i for i, (_, _, source) in enumerate(EDIT) if source == index]
        split = f",split={len(uses)}" if len(uses) > 1 else ""
        graph.append(f"[{index}:v]fps=30,setsar=1,format=yuv420p{split}" + "".join(f"[v{i}]" for i in uses))
    for i, (start, end, source) in enumerate(EDIT):
        part = "color=c=black:s=1536x936:r=30," if source is None else f"[v{i}]"
        if source == 1:
            part += "loop=loop=-1:size=120:start=0,"
        graph.append(f"{part}trim=end_frame={end-start},setpts=N/(30*TB)[t{i}]")
    graph.append("".join(f"[t{i}]" for i in range(len(EDIT))) + f"concat=n={len(EDIT)}:v=1:a=0[v]")
    inputs += ["-filter_complex", ";".join(graph), "-map", "[v]"]
    encode(ffmpeg, inputs, 0, EDIT[-1][1],
           ["-color_range", "tv", "-colorspace", "smpte170m", "-color_primaries", "smpte170m",
            "-color_trc", "smpte170m"], ["-r", "30", "-level:v", "4.1"])


def main():
    mode, *specs = sys.argv[1:]
    if not specs or mode not in ("sos", "stage"):
        raise ValueError("Expected stage or sos and sha256:frames arguments")
    ffmpeg = Path(sys.executable).resolve().parent.parent / "ffmpeg" / "ffmpeg.exe"
    if not ffmpeg.is_file():
        raise FileNotFoundError(ffmpeg)
    threading.Thread(target=watch_parent, daemon=True).start()
    videos = []
    for i, spec in enumerate(specs):
        if CANCELLED.is_set():
            raise InterruptedError("Video preparation cancelled")
        digest, frames = spec.split(":")
        video = demux(i, digest)
        if mode == "sos":
            videos.append(video)
        else:
            convert(ffmpeg, i, video, int(frames))
            print(i + 1, flush=True)
    if mode == "sos":
        if len(videos) != 4:
            raise ValueError("Expected four SOS movies")
        assemble_sos(ffmpeg, videos)
        print(1, flush=True)


if __name__ == "__main__":
    main()

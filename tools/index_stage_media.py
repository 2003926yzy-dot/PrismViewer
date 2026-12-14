"""Bind every playable stage-video hash to a verified in-game TextAsset address."""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path

from audit_stage_video_catalog import DATA, ROOTS, GameBundles, table
from build_sos_stage_video import ASSETS, SOURCE_COUNTS


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("audit", type=Path)
    cli.add_argument("--data", type=Path, default=DATA)
    cli.add_argument("--roots", type=Path, nargs="+", default=ROOTS)
    args = cli.parse_args()
    audit = {r["bundle"]:r for r in json.loads(args.audit.read_text("utf-8")) if r["kind"] == "unity"}
    catalog = json.loads((args.data / "prism_stage_video_catalog.json").read_text("utf-8"))
    aliases = defaultdict(list)
    for a, b, *_ in table(args.data / "prism_game_bundle_aliases.tsv"):
        aliases[a].append(b)

    def source(bundle, digest, frames):
        game = GameBundles(args.roots, {}, aliases, {}, {})
        env = game.load(bundle)
        if env is None:
            raise FileNotFoundError(bundle)
        matched = []
        for address, ref in env.container.items():
            if ref.type.name != "TextAsset":
                continue
            data = ref.read().m_Script
            if isinstance(data, str):
                data = data.encode("utf-8", "surrogateescape")
            if data.startswith(b"CRID") and hashlib.sha256(data).hexdigest() == digest:
                matched.append(address)
        if len(matched) != 1:
            raise ValueError(f"{bundle} expected one TextAsset with hash {digest}, got {matched}")
        return dict(bundle=bundle, address=matched[0], sha256=digest, frames=frames)

    by_hash = {}
    for stage in catalog["stages"]:
        row = audit[stage["bundle"]]
        for clip in stage["clips"]:
            movie, = (c for c in row["movie"] + row["outsideMovies"] if c["clip"] == clip["title"]
                      and abs(c["start"] - clip["start"]) < .0001 and c["path"][-1] == clip["path"].split("/")[-1])
            digest = Path(clip["file"]).stem
            if clip["fps"] != 30 or movie["applyTargetAlpha"]:
                raise ValueError(clip["title"])
            if digest not in by_hash:
                by_hash[digest] = source(movie["asset"]["bundle"], digest, clip["frames"])
            if by_hash[digest]["frames"] != clip["frames"]:
                raise ValueError("Inconsistent frame count for " + digest)
    sos = [source(*ASSETS[name], SOURCE_COUNTS[name]) for name in ("in", "loop", "fade", "out")]
    output = args.data / "prism_stage_media.json"
    output.write_text(json.dumps(dict(sources=list(by_hash.values()), sos=sos), indent=2), "utf-8")
    print(f"Verified {len(by_hash)} stage movies and {len(sos)} SOS sources in {len(catalog['stages'])} stages")


if __name__ == "__main__":
    main()

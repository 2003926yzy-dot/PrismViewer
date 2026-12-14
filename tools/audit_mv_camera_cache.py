"""Read-only inventory of authored camera JSON in the game's hashed LZ4 cache."""

import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re

import lz4.frame

FILE = re.compile(r"[A-Z2-7]{26}\Z")
LZ4 = b"\x04\x22\x4d\x18"
MAX_CAMERA_BYTES = 12 * 1024 * 1024


def resource_label(key):
    """CRC-64/ECMA-182 of the lowercase ASCII resource basename."""
    key = key.replace("\\", "/").rsplit("/", 1)[-1].lower()
    label = 0
    for char in key.encode("ascii"):
        label ^= char << 56
        for _ in range(8):
            label = ((label << 1) ^ (0x42f0e1eba9ea3693 if label >> 63 else 0)) & 0xffffffffffffffff
    return label


def varuint(value):
    result = bytearray()
    while value >= 128:
        result.append((value & 127) | 128)
        value >>= 7
    result.append(value)
    return bytes(result)


def verify_filename(key, path):
    # Exact Limelight CatalogDefinition.GetRealName naming for local raw data.
    # The checksum is XXH64 of the on-disk bytes, seeded with their length.
    import xxhash

    size = path.stat().st_size
    if not 32 <= size <= MAX_CAMERA_BYTES:
        raise ValueError(f"File outside camera payload budget: {path}")
    data = path.read_bytes()
    checksum = xxhash.xxh64_intdigest(data, seed=len(data))
    label = resource_label(key)
    identity = base64.b32encode(hashlib.md5(
        checksum.to_bytes(8, "big") + varuint(len(data)) + label.to_bytes(8, "big")
    ).digest()).decode("ascii").rstrip("=")
    if identity != path.name:
        raise ValueError(f"Catalog identity mismatch for {key}: expected {identity}, got {path.name}")
    return {"key": key, "file": identity, "size": len(data), "crc64_label": f"{label:016x}",
            "xxh64": f"{checksum:016x}", "sha256": hashlib.sha256(data).hexdigest()}


def inspect(path):
    if not 32 <= path.stat().st_size <= MAX_CAMERA_BYTES:
        return None
    with path.open("rb") as fp:
        prefix = fp.read(128)
        if not prefix.startswith(LZ4):
            return None
        # LZ4 frames begin with the first JSON literals. Decompress only
        # camera-shaped files, not the unrelated scenarios or asset bundles.
        if not any(key in prefix for key in (b"cameraWorkData", b"customCameraMoveData", b"cameraMoveData", b"cameraPos")):
            return None
        info = lz4.frame.get_frame_info(prefix)
        if not 0 < info["content_size"] <= MAX_CAMERA_BYTES:
            raise ValueError(f"Unsupported camera payload size: {path.name}")
        fp.seek(0)
        decoded = lz4.frame.decompress(fp.read())
    data = json.loads(decoded)
    if not isinstance(data, dict):
        return None
    cuts = data.get("cameraWorkData", [])
    moves = data.get("customCameraMoveData", data.get("cameraMoveData", []))
    return {
        "file": path.name,
        "bytes": len(decoded),
        "keys": list(data),
        "cuts": [[c.get(k) for k in ("frameRate", "startFrame", "stopFrame", "objectList", "cameraType", "moveID")]
                 for c in cuts],
        "moves": [[m.get("moveID"), len(m.get("cameraPos", []))] for m in moves],
        "embedded_names": sorted({v.decode("ascii") for v in
                                  re.findall(rb"[a-z0-9_]*fuysos[a-z0-9_]*", decoded, re.I)}, key=str.lower),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path,
                        default=Path(os.environ["LOCALAPPDATA"]).parent / "LocalLow/BNE/imasscprism/D")
    parser.add_argument("--verify", nargs=2, metavar=("RESOURCE_KEY", "CACHE_FILENAME"),
                        help="validate one candidate by exact catalog identity (requires Python xxhash)")
    args = parser.parse_args()
    if args.verify:
        key, filename = args.verify
        if not FILE.fullmatch(filename):
            parser.error("invalid cache filename")
        path = args.cache / filename[:2] / filename
        identity = verify_filename(key, path)
        camera = inspect(path)
        if camera is None:
            raise ValueError(f"Verified cache identity is not a camera payload: {path}")
        print(json.dumps({"identity": identity, "camera": camera}, separators=(",", ":"), ensure_ascii=True))
        return
    for shard in sorted(args.cache.iterdir()):
        if not re.fullmatch(r"[A-Z2-7]{2}", shard.name) or not shard.is_dir():
            continue
        for path in shard.iterdir():
            if not FILE.fullmatch(path.name) or path.name[:2] != shard.name or not path.is_file():
                continue
            row = inspect(path)
            if row is not None:
                print(json.dumps(row, separators=(",", ":"), ensure_ascii=True), flush=True)


if __name__ == "__main__":
    main()

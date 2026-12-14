"""Read UnityFS directory metadata only; never write to the installed game/cache."""
import argparse
import concurrent.futures
import io
import json
import lzma
import os
import struct
import time
from pathlib import Path

import lz4.block


def cstring(stream):
    value = bytearray()
    while len(value) < 1024:
        char = stream.read(1)
        if not char:
            raise ValueError("truncated string")
        if char == b"\0":
            return value.decode("utf-8", errors="replace")
        value.extend(char)
    raise ValueError("oversized string")


def bundle_nodes(path):
    with open(path, "rb") as stream:
        first = stream.read(12)
        base = 0 if first.startswith(b"UnityFS\0") else 4
        if first[base:base + 8] != b"UnityFS\0":
            return None
        stream.seek(base + 8)
        version, = struct.unpack(">I", stream.read(4))
        cstring(stream)
        cstring(stream)
        size, packed_size, unpacked_size, flags = struct.unpack(">QIII", stream.read(20))
        if packed_size > 1024 * 1024 or unpacked_size > 4 * 1024 * 1024:
            raise ValueError("oversized directory")
        if version >= 7:
            stream.seek(base + ((stream.tell() - base + 15) // 16) * 16)
        if flags & 0x80:
            stream.seek(base + size - packed_size)
        packed = stream.read(packed_size)
        codec = flags & 0x3f
        if codec in (2, 3):
            data = lz4.block.decompress(packed, uncompressed_size=unpacked_size)
        elif codec == 0:
            data = packed
        elif codec == 1:
            data = lzma.decompress(packed)
        else:
            return None
        info = io.BytesIO(data)
        info.seek(16)
        blocks, = struct.unpack(">I", info.read(4))
        info.seek(blocks * 10, 1)
        nodes, = struct.unpack(">I", info.read(4))
        result = []
        for _ in range(nodes):
            info.read(20)
            result.append(cstring(info))
        return {"file": Path(path).name, "nodes": result}


def scan_one(path):
    try:
        return bundle_nodes(path)
    except (OSError, ValueError, struct.error, lz4.block.LZ4BlockError):
        return None


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", action="append", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--reference-root")
    parser.add_argument("--aliases-output")
    args = parser.parse_args()
    files = [str(Path(folder) / name) for root in args.root for folder, _, names in os.walk(root) for name in names]
    start = time.monotonic()
    records = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        for number, record in enumerate(pool.map(scan_one, files), 1):
            if record:
                records.append(record)
            if number % 10000 == 0:
                print(f"{number}/{len(files)} bundles={len(records)} seconds={time.monotonic()-start:.1f}", flush=True)
    Path(args.output).write_text(json.dumps(records, separators=(",", ":")), encoding="utf-8")
    print(f"COMPLETE files={len(files)} bundles={len(records)} seconds={time.monotonic()-start:.1f} output={args.output}", flush=True)
    if args.reference_root and args.aliases_output:
        by_node = {}
        present = {record["file"] for record in records}
        for record in records:
            for node in record["nodes"]:
                if node.endswith(".resS"):
                    continue
                by_node.setdefault(node, set()).add(record["file"])
        aliases = []
        missing = []
        for path in sorted(Path(args.reference_root).iterdir()):
            if not path.is_file() or path.name in present:
                continue
            info = bundle_nodes(str(path))
            nodes = [node for node in info["nodes"] if not node.endswith(".resS")]
            matches = set.intersection(*(by_node.get(node, set()) for node in nodes)) if nodes else set()
            # Never guess among candidates or use filenames/size/role similarity.
            if len(matches) == 1:
                aliases.append((path.name, next(iter(matches)), ",".join(nodes)))
            else:
                missing.append(path.name)
        output = "# catalog_bundle\tgame_bundle\texact_CAB_identity\n"
        output += "".join("\t".join(row) + "\n" for row in aliases)
        Path(args.aliases_output).write_text(output, encoding="utf-8")
        print(f"ALIASES exact={len(aliases)} unresolved={len(missing)} output={args.aliases_output}", flush=True)


if __name__ == "__main__":
    main()

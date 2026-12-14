"""Match original local MV stages and cameras by their exact resource keys."""
import argparse
import base64
import csv
import hashlib
import json
import math
import os
from collections import Counter, defaultdict
from pathlib import Path, PurePosixPath
import re
import subprocess
import tempfile

import lz4.frame
import xxhash

from audit_mv_camera_cache import resource_label, varuint, verify_filename
from audit_stage_video_catalog import DATA, ROOTS, GameBundles, sources, table


def lip_sources(songs, cache):
    stems = {key.split('_', 1)[1]: key for key in songs}
    addresses = defaultdict(set)
    for kind, path, bundle, *_ in table(DATA / 'asset_catalog.txt'):
        name = PurePosixPath(path).name.lower()
        stem, _, singer = name.removesuffix('.asset').partition('_')
        if kind == 'AssetBundle' and name.endswith('.asset') and stem in stems and re.fullmatch(r'[a-z]+', singer):
            addresses[stems[stem]].add((bundle, path.lower()))

    aliases = defaultdict(list)
    for key, name, *_ in table(DATA / 'prism_game_bundle_aliases.tsv'):
        aliases[key].append(name)
    dependencies = json.loads((DATA / 'prism_dep_map.json').read_bytes())
    for key, dependency, *_ in table(DATA / 'prism_game_dependency_additions.tsv'):
        if key != 'bundle':
            dependencies.setdefault(key, []).append(dependency)
    bundles = GameBundles([cache, *ROOTS[1:]], dependencies, aliases, {}, {})

    for key in songs:
        found = []
        for bundle, address in sorted(addresses[key]):
            env = bundles.load(bundle)
            if env is None or address not in env.container:
                continue
            asset = env.container[address]
            if asset.type.name != 'MonoBehaviour':
                continue
            owner = asset.deref()
            data = owner.read_typetree()
            script = bundles.resolve(owner, data['m_Script'])
            if script is None:
                continue
            identity = script.read_typetree()
            if (identity['m_Namespace'], identity['m_ClassName'], identity['m_AssemblyName']) != (
                    'PRISM', 'LipSyncTable', 'PRISM.Legacy'):
                continue
            name = data['m_Name']
            frames = data['datas']
            if name.lower() != PurePosixPath(address).stem or data['frameRate'] <= 0 or not frames:
                raise ValueError(f'Invalid original lip track for {key}: {address}')
            found.append(dict(bundle=bundle, address=address, name=name, frameRate=data['frameRate'],
                              offsetFrame=data['offsetFrame'], frameCount=len(frames)))
        if len(found) != 1:
            raise ValueError(f'Expected one authored vocal lip track for {key}, found {len(found)}')
        yield key, found[0]


def audio_sources(songs, cache, vgmstream):
    """Find the exact main cue and sample format of each local music bank."""
    if not vgmstream.is_file():
        raise FileNotFoundError(f'vgmstream is required to verify live music cues: {vgmstream}')
    pattern = re.compile(rb'\0(' + b'|'.join(key.encode('ascii') for key in songs) + rb')\0', re.I)
    banks = defaultdict(dict)
    for root_name, root in [('download', cache), ('installed', ROOTS[1])]:
        for shard in root.iterdir():
            if not shard.is_dir() or not re.fullmatch(r'[A-Z2-7]{2}', shard.name):
                continue
            for path in shard.iterdir():
                if not re.fullmatch(r'[A-Z2-7]{26}', path.name) or not path.is_file():
                    continue
                size = path.stat().st_size
                if not 4096 <= size <= 12 * 1024 * 1024:
                    continue
                with path.open('rb') as stream:
                    if stream.read(4) != b'@UTF':
                        continue
                    head = stream.read(64 * 1024)
                for key in {match.decode('ascii').lower() for match in pattern.findall(head)}:
                    try:
                        identity = verify_filename(key + '.acb', path)
                    except ValueError:
                        continue
                    banks[key].setdefault(path.name, (root_name, path, identity))

    for key in songs:
        candidates = banks[key]
        if len(candidates) != 1:
            raise ValueError(f'Expected one identified ACB for {key}, found {len(candidates)}')
        root_name, path, identity = next(iter(candidates.values()))
        with tempfile.TemporaryDirectory(prefix='prismviewer-audio-cue-') as folder:
            alias = Path(folder) / (key + '.acb')
            os.link(path, alias)
            result = subprocess.run([str(vgmstream), '-I', '-S', '0', str(alias)], check=True,
                                    capture_output=True, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
        streams = [json.loads(line) for line in result.stdout.splitlines()]
        # Several ACB cues can refer to the same physical subsong.
        main = [(s, name) for s in streams for name in s['streamInfo']['name'].split('; ') if name.lower() == key]
        if len(main) != 1:
            raise ValueError(f'Expected one main cue in {key}.acb, found {len(main)}')
        (cue, name), = main
        if cue['loopingInfo'] is not None or cue['channels'] != 2 or cue['numberOfSamples'] < cue['sampleRate']:
            raise ValueError(f'Expected one complete stereo main cue in {key}.acb')
        yield key, dict(root=root_name, file=identity['file'], sha256=identity['sha256'], size=identity['size'],
                        cue=name, subsong=cue['streamInfo']['index'],
                        sampleRate=cue['sampleRate'], samples=cue['numberOfSamples'])


def camera_contract(data, end_frame):
    """Supported ordinary single-performer Drone camera contract."""
    cuts = data.get('cameraWorkData') or []
    moves = data.get('customCameraMoveData') or []
    by_id = {move['moveID']: move for move in moves}
    if (not cuts or cuts[0].get('startFrame') != 0 or len(by_id) != len(moves)
            or any(a['startFrame'] >= b['startFrame'] for a, b in zip(cuts, cuts[1:]))):
        return False
    prior = -1
    poses = {'Stage', 'FaceUp', 'BustUp', 'UpperUp', 'LowerUp', 'FullBody', 'LeftHand', 'RightHand'}
    for cut in cuts:
        frame = cut.get('startFrame', -1)
        if frame >= end_frame:
            break
        if not prior < frame < end_frame or cut.get('frameRate', 60) != 60 or cut.get('cameraType') != 'Drone':
            return False
        prior = frame
        targets = cut.get('objectList')
        pose = cut.get('shootingType')
        if targets not in ([], [1]) or pose not in poses:
            return False
        actor_target = targets == [1] and pose != 'Stage'
        if cut.get('moveTrace') not in ((-1, 0, 2) if actor_target else (0, -1)):
            return False
        if cut.get('useStartTargetData'):
            if not actor_target or cut.get('moveTrace') != -1 or any(not math.isfinite(cut[point][axis])
                                       for point in ('targetBasePoint', 'targetNormalized') for axis in 'xyz'):
                return False
        elif any(cut.get(point, {}).get(axis) for point in ('targetBasePoint', 'targetNormalized') for axis in 'xyz'):
            return False
        speed = cut.get('moveSpeed', 0)
        if (not math.isfinite(speed) or speed <= 0 or cut.get('moveTransition', 0) or cut.get('stopFrame', 0)
                or cut.get('flip')):
            return False
        if (cut.get('clippingList') not in ([1], []) or cut['clippingList'] == [] and actor_target or cut.get('swayReset')):
            return False
        move = by_id.get(cut.get('moveID'), {})
        samples = [len(move.get(name, [])) for name in ('cameraPos', 'tiltPanRoll', 'zoom')]
        easing = cut.get('easing') or {}
        keys = easing.get('m_Curve', [])
        if (not samples[0] or len(set(samples)) != 1 or len(keys) < 2 or keys[0]['time'] != 0
                or not 0 < keys[-1]['time'] <= 1 or keys[-1]['time'] < 1 and easing.get('m_PostInfinity') != 2):
            return False
        if any(key.get('weightedMode', 0) for key in keys) or any(a['time'] >= b['time'] for a, b in zip(keys, keys[1:])):
            return False
    return True


def build(index, cache, vgmstream):
    stage_sources, _ = sources(True)
    stages = defaultdict(set)
    for bundle, descriptors in stage_sources.items():
        for _, kind, address, _ in descriptors:
            scene = PurePosixPath(address).name.lower()
            if kind == 'unity' and re.fullmatch(r'[0-8][0-9]{2}_[a-z0-9_]+\.unity', scene):
                stages[scene[:-6]].add(bundle)
    verified_scenes = defaultdict(set)
    for _, kind, bundle, address, _, _, status in table(DATA / 'prism_assembled_stage_catalog.tsv'):
        if kind == 'unity' and status == 'verified':
            verified_scenes[PurePosixPath(address).stem.lower()].add(bundle)
    for key, bundles in stages.items():
        if len(bundles) > 1 and len(verified_scenes[key]) == 1:
            stages[key] = verified_scenes[key]
    labels = {key: resource_label(key + '_camera.json').to_bytes(8, 'big') for key in stages}
    videos = {row['bundle'] for row in json.loads((DATA / 'prism_stage_video_catalog.json').read_text(encoding='utf-8'))['stages']
              if row['state'] == 'verified'}
    motions = defaultdict(list)
    first_slot_motions = defaultdict(list)
    with (DATA / 'prism_animation_clip_catalog.tsv').open(encoding='utf-8-sig', newline='') as stream:
        for row in csv.DictReader(stream, delimiter='\t'):
            if row['role'] != 'Humanoid':
                continue
            name = row['name'].lower().removesuffix('.anim')
            if name in stages:
                motions[name].append(row)
            elif name.endswith('_01') and name[:-3] in stages:
                first_slot_motions[name[:-3]].append(row)
    matches = defaultdict(list)
    with index.open(encoding='utf-8-sig') as stream:
        for line in stream:
            row = json.loads(line)
            if not row.get('cuts'):
                continue
            file = row['file']
            if not re.fullmatch(r'[A-Z2-7]{26}', file):
                raise ValueError(f'Invalid camera file identity: {file}')
            path = cache / file[:2] / file
            if not path.is_file():
                continue
            data = path.read_bytes()
            prefix = xxhash.xxh64_intdigest(data, seed=len(data)).to_bytes(8, 'big') + varuint(len(data))
            digest = base64.b32decode(file + '======')
            for key, label in labels.items():
                if hashlib.md5(prefix + label).digest() == digest:
                    payload = lz4.frame.decompress(data)
                    matches[key].append((file, data, payload, json.loads(payload)))
                    break

    rows = []
    for key, bundles in sorted(stages.items()):
        entry = {'key': key, 'bundle': next(iter(bundles)) if len(bundles) == 1 else ''}
        authored = matches[key]
        if len(authored) != 1 or len(bundles) != 1:
            rows.append(entry | {'state': 'ambiguous' if len(authored) > 1 or len(bundles) != 1 else 'camera-missing'})
            continue
        file, raw, payload, data = authored[0]
        cuts = data['cameraWorkData']
        performers = max((max(cut.get('objectList') or [], default=0) for cut in cuts), default=0)
        entry |= dict(performers=performers, cuts=len(cuts), cameraFile=file, cameraSize=len(raw),
                      cameraDecodedSize=len(payload), cameraSha256=hashlib.sha256(raw).hexdigest())
        candidates = motions[key] + (first_slot_motions[key] if performers == 1 else [])
        motion, = candidates if len(candidates) == 1 else (None,)
        if motion:
            entry |= dict(bodyClip=motion['name'], bodyBundle=motion['bundle'], endFrame=round(float(motion['length']) * 60) - 1)
        if key == '019_fuysos':
            state = 'sos'
        elif performers != 1:
            state = 'cast'
        elif not motion:
            state = 'motion'
        elif entry['bundle'] not in videos:
            state = 'stage'
        elif not camera_contract(data, entry['endFrame']):
            state = 'camera-mode'
        else:
            state = 'solo'
        rows.append(entry | {'state': state})
    playable = [row['key'] for row in rows if row['state'] in ('sos', 'solo')]
    lip_by_song = dict(lip_sources(playable, cache))
    audio_by_song = dict(audio_sources(playable, cache, vgmstream))
    for row in rows:
        if row['key'] in lip_by_song:
            row['lip'] = lip_by_song[row['key']]
            row['audio'] = audio_by_song[row['key']]
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('camera_index', type=Path, help='JSONL from audit_mv_camera_cache.py')
    parser.add_argument('--cache', type=Path, default=ROOTS[0])
    parser.add_argument('--vgmstream', type=Path,
                        default=DATA.parent / 'PrismTools/vgmstream/vgmstream-cli.exe')
    parser.add_argument('--out', type=Path, default=DATA / 'prism_live_catalog.json')
    args = parser.parse_args()
    rows = build(args.camera_index, args.cache, args.vgmstream.resolve())
    args.out.write_text(json.dumps({'rows': rows}, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(len(rows), dict(Counter(row['state'] for row in rows)))
    print('Solo camera contracts:', ', '.join(row['key'] for row in rows if row['state'] == 'solo'))


if __name__ == '__main__':
    main()

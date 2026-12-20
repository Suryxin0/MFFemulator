"""Extract the active S.H.I.E.L.D. maximum and the full level table from the text bundle."""

import argparse
import hashlib
import json
from pathlib import Path


def export(bundle: Path, output: Path) -> None:
    import UnityPy

    wanted = {'GAME_CONFIG', 'SHIELD_LEVEL'}
    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != 'MonoBehaviour' or obj.peek_name() not in wanted:
            continue
        tree = obj.read_typetree()
        tables[tree['m_Name']] = tree
    levels = sorted(tables['SHIELD_LEVEL']['values'], key=lambda row: row['shieldLevel'])
    maximum = tables['GAME_CONFIG']['ShieldLevelMax']
    if maximum <= 1 or [row['shieldLevel'] for row in levels] != list(range(1, len(levels) + 1)) or maximum > len(levels):
        raise ValueError('S.H.I.E.L.D. level table must cover the active level range')
    fields = ('shieldLevel', 'exp', 'maxKey', 'unlockArmorySlot', 'unlockTeamGroup', 'antimatterMax', 'unlockUruSlotNo')
    artifact = {
        'sourceVersion': '12.4.1',
        'bundleSha256': hashlib.sha256(bundle.read_bytes()).hexdigest(),
        'formatRevision': 1,
        'maximumLevel': maximum,
        'levels': [{field: row[field] for field in fields} for row in levels],
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(artifact, ensure_ascii=False, indent=2) + '\n', encoding='utf-8', newline='\n')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    export(args.bundle, args.output)

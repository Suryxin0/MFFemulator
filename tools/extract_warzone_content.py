"""Export Otherworld Battle rules from the target Unity text bundle."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import multimap


TABLES = {
    'WARZONE', 'WARZONE_BUFF_LEVEL', 'WARZONE_BUFF_LIST', 'WARZONE_LEAGUE',
    'WARZONE_PASS', 'WARZONE_PASS_REWARD', 'WARZONE_PASS_STEP', 'WARZONE_PRICE',
    'WARZONE_REWARD', 'WARZONE_STAGE_ABILITY', 'GAME_CONFIG', 'ACHIEVEMENTS',
}


def extract(bundle: Path, output: Path) -> None:
    import UnityPy

    tables = {}
    asset_tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != 'MonoBehaviour':
            continue
        name = obj.peek_name()
        if name in {'STAGE', 'CARD_CONTENTS'}:
            asset_tables[name] = obj.read_typetree()
            continue
        if name not in TABLES:
            continue
        tree = obj.read_typetree()
        rows = tree.get('values', tree.get('list', tree))
        if name == 'GAME_CONFIG':
            rows = {key: value for key, value in rows.items() if 'WARZONE' in key.upper()}
        elif name == 'ACHIEVEMENTS':
            rows = [row for row in rows if row['categoryId'] in (1301, 1302, 1303)]
        tables[name] = rows
    if missing := TABLES - tables.keys():
        raise ValueError(f'Missing Otherworld tables: {sorted(missing)}')
    battle_stage = tables['GAME_CONFIG']['WARZONE_STAGE_ID']
    stage, = (row for row in asset_tables['STAGE']['values'] if row['stageId'] == battle_stage)
    stage_type = stage['stageType']
    auto_tickets = stage['clearTicketConsumption'] if stage['enableAutoStage'] else 0
    card_group, = (group for group, entries in multimap(asset_tables['CARD_CONTENTS']).items()
                   if any(entry['stageType'] == stage_type for entry in entries))
    artifact = {
        'schemaVersion': 1,
        'sourceVersion': '12.4.1',
        'bundleSha256': hashlib.sha256(bundle.read_bytes()).hexdigest(),
        'cardGroup': card_group,
        'autoClearTickets': auto_tickets,
        # Observed in the 12.4.1 region 1 SyncData for season 24.
        'observedRankCalculationSeconds': {'24': 7200},
        'tables': tables,
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    encoded = json.dumps(artifact, ensure_ascii=False, sort_keys=True, separators=(',', ':')) + '\n'
    output.write_bytes(gzip.compress(encoded.encode('utf-8'), mtime=0))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output)

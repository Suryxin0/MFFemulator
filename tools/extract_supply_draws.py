"""Extract supply candidates and assign verified or approved local weights."""

import argparse
from collections import defaultdict
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed, multimap
from extract_shop_content import match_odds
from extract_sword_content import read_tables


def export(bundle: Path, public_odds: Path, existing: list[Path], output: Path) -> None:
    tables = read_tables(bundle, {'ITEM', 'RANDOM_PICK', 'HERO_LIST'})
    items = keyed(tables['ITEM'])
    heroes = keyed(tables['HERO_LIST'])
    supply_ids = {row['useValue'] for row in items.values() if row['itemType'] == 300}
    current = hashlib.sha256(bundle.read_bytes()).hexdigest()
    with gzip.open(public_odds, 'rt', encoding='utf-8') as source:
        published = json.load(source)
    shipped_pools = set()
    for path in existing:
        with gzip.open(path, 'rt', encoding='utf-8') as source:
            shipped = json.load(source)
        if (published['schema_version'] != 1 or published['clientVersion'] != shipped['sourceVersion']
                or shipped['bundleSha256'] != current or published['probVersion'] != shipped['probabilityRevision']):
            raise ValueError('Supply candidates and probabilities must be from the same release')
        shipped_pools.update(map(int, shipped['draws']))
        shipped_pools.update(map(int, shipped.get('artifactCandidates', {})))
        shipped_pools.update(map(int, shipped.get('heroMailDraws', {})))

    groups = defaultdict(list)
    for category in (3, 4):
        partition = published['partitions'][str(category)]['0']['0']
        if partition['probVersion'] != published['probVersion'] or partition['categoryType'] != category:
            raise ValueError('Public supply probabilities belong to another partition')
        for group in partition['groups']:
            start = group['start']
            rows = partition['rows'][start:start + group['count']]
            if len(rows) != group['count'] or any((row['cType'], row['c1'], row['c2']) !=
                                                 (category, group['c1'], group['c2']) for row in rows):
                raise ValueError('Public probability rows belong to another group')
            groups[group['c2']].append(rows)

    candidates = supply_ids - shipped_pools
    draws = {}
    currency_types = (2, 3, 4, 6, 14, 28)
    for pool, rows in sorted(multimap(tables['RANDOM_PICK'], candidates).items()):
        # Preserve exact outcomes. Conditional rows and ambiguous duplicate outcomes keep their owning domain.
        if any(row['qty'] <= 0 or row['isn'] or row['vipLevel'] or not (
                row['Type'] in currency_types and row['value'] >= 0
                or row['Type'] == 100 and row['value'] in items
                or row['Type'] == 200 and row['qty'] == 1 and row['value'] in heroes)
               for row in rows):
            continue
        by_outcome = {(row['Type'], row['value'], row['qty']): row for row in rows}
        if any(by_outcome[row['Type'], row['value'], row['qty']] != row for row in rows):
            continue
        # Identical rows describe one reward outcome. Different quantities remain separate candidates.
        added_outcomes = len(by_outcome) != len(rows) or any(
            row['Type'] == 6 or row['Type'] in currency_types and row['value'] != 0 for row in rows)
        rows = list(by_outcome.values())
        matches = []
        for group in groups.get(pool, []):
            matched = match_odds(rows, [group]) or match_odds(rows, [group], reward_types=(200,), published_type=5)
            if not matched and added_outcomes:
                matched = match_odds(rows, [group], reward_types=(*currency_types, 100))
            if matched:
                matches.append(sorted(matched, key=lambda row: (row['type'], row['value'], row['quantity'])))
        if matches:
            if all(match == matches[0] for match in matches[1:]):
                draws[pool] = dict(weightSource='public', rows=matches[0])
            continue
        # Equal local weights. Preserve the target table's row order when distributing integer remainder.
        weight, remainder = divmod(1_000_000, len(rows))
        draws[pool] = dict(weightSource='local-equal', rows=[dict(
            type=row['Type'], value=row['value'], quantity=row['qty'], highlight=row['highlightCount'],
            jackpot=row['jackpot'], weight=weight + (index < remainder)) for index, row in enumerate(rows)])

    artifact = {'formatRevision': 3, 'sourceVersion': published['clientVersion'], 'bundleSha256': current,
                'probabilityRevision': published['probVersion'],
                'probabilitySha256': hashlib.sha256(public_odds.read_bytes()).hexdigest(), 'draws': draws}
    output.parent.mkdir(parents=True, exist_ok=True)
    raw = (json.dumps(artifact, separators=(',', ':')) + '\n').encode('utf-8')
    output.write_bytes(gzip.compress(raw, mtime=0))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--public-odds', type=Path, required=True)
    parser.add_argument('--existing', type=Path, required=True, nargs='+')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    export(args.bundle, args.public_odds, args.existing, args.output)

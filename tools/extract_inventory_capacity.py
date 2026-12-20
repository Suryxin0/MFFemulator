"""Extract the inventory expansion step and price from the 12.4.1 data bundle."""

import argparse
import hashlib
import json
from pathlib import Path


def export(bundle: Path, output: Path) -> None:
    import UnityPy

    configs = [obj.read_typetree() for obj in UnityPy.load(str(bundle)).objects
               if obj.type.name == 'MonoBehaviour' and obj.peek_name() == 'GAME_CONFIG']
    config, = configs
    slots = config['InventoryAdd']
    price = config['InventoryAddPrice']
    if slots <= 0 or price <= 0:
        raise ValueError('Inventory expansion requires a positive step and price')
    artifact = {'sourceVersion': '12.4.1', 'bundleSha256': hashlib.sha256(bundle.read_bytes()).hexdigest(),
                'slots': slots, 'crystalCost': price}
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(artifact, indent=2) + '\n', encoding='utf-8', newline='\n')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    export(args.bundle, args.output)

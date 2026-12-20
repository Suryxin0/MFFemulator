"""Extract the 12.4.1 lobby-theme ownership definitions."""

import argparse
import hashlib
import json
from pathlib import Path


def export(bundle: Path, output: Path) -> None:
    import UnityPy

    wanted = {'GAME_CONFIG', 'LOBBY_THEME'}
    tables = {obj.peek_name(): obj.read_typetree() for obj in UnityPy.load(str(bundle)).objects
              if obj.type.name == 'MonoBehaviour' and obj.peek_name() in wanted}
    default_theme = tables['GAME_CONFIG']['DEFAULT_LOBBYTHEME']
    rows = tables['LOBBY_THEME']['values']
    themes = {row['ItemId']: row['LobbyThemeId'] for row in rows}
    if len(themes) != len(rows) or len(set(themes.values())) != len(themes) or default_theme not in themes.values():
        raise ValueError('Lobby-theme table has an invalid ownership mapping')
    artifact = {'sourceVersion': '12.4.1', 'bundleSha256': hashlib.sha256(bundle.read_bytes()).hexdigest(),
                'defaultTheme': default_theme, 'themes': dict(sorted(themes.items()))}
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(artifact, indent=2) + '\n', encoding='utf-8', newline='\n')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    export(args.bundle, args.output)

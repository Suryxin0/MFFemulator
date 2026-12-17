"""Rebuild Phase13 public content from pinned local assets and decoded samples."""

import argparse
import hashlib
import json
from pathlib import Path
import tempfile

from extract_hero_growth_content import extract as hero_extract
from extract_skill_content import extract as skill_extract
from extract_story_content import extract as story_extract
from extract_starter_template import extract as starter_extract


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--legacy-root", type=Path, required=True)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--starter-state", type=Path, required=True)
    parser.add_argument("--catalog", type=Path, required=True)
    parser.add_argument("--report", type=Path, required=True)
    args = parser.parse_args()
    project = Path(__file__).resolve().parents[1]
    runtime = project / "content/12.4.1"
    legacy = args.legacy_root / "work/decoded_private"
    captures = legacy / "exp_chip_20260906_000124"
    with tempfile.TemporaryDirectory(prefix="phase13-content-") as directory:
        rebuilt = Path(directory)
        starter_extract(args.starter_state, rebuilt / "starter-template.json")
        hero_extract(args.bundle, rebuilt / "hero-growth-content.json",
                     legacy / "20260914_223143_20260913_aro/decoded/20260914_223143_20260913_aro_008.json",
                     runtime / "team-response.json", rebuilt / "hero-growth-shapes.json",
                     captures / "awakening_complete_decoded/awakening_complete_snapshot_005.json",
                     captures / "awakening_complete_decoded/awakening_complete_snapshot_002.json",
                     captures / "decoded/exp_chip_20260906_000124_013.json", args.starter_state)
        skill_extract(args.catalog, legacy / "hero_skill_upgrade/mff_hero_skill_upgrade_002.json",
                      rebuilt / "starter-template.json", runtime / "team-response.json", rebuilt / "skill-content.json",
                      rebuilt / "enhance-skill-shape.json", rebuilt / "hero-growth-content.json",
                      runtime / "higher-growth-content.json")
        story_extract(args.bundle, legacy / "local_guest_story_state.json", rebuilt / "story-content.json",
                      finish_capture=legacy / "story_1_1_repeat/mff_story_1_1_repeat_004.json",
                      stage_ids=(490101, 490102, 490103, 490201, 490202, 490203))
        verified = {}
        for filename in ["hero-growth-content.json", "hero-growth-shapes.json", "skill-content.json", "story-content.json", "starter-template.json",
                         "enhance-skill-shape.json"]:
            expected = runtime / filename if filename != "enhance-skill-shape.json" else project / "tests/MFFemulator.Tests/Fixtures" / filename
            if expected.read_bytes() != (rebuilt / filename).read_bytes():
                raise ValueError(f"Content reproduction differs: {filename}")
            verified[filename] = hashlib.sha256(expected.read_bytes()).hexdigest()
        hero = json.loads((rebuilt / "hero-growth-content.json").read_bytes())
        skill = json.loads((rebuilt / "skill-content.json").read_bytes())
        summary = {"targetVersion": "12.4.1", "bundleSha256": hero["bundleSha256"],
                   "verification": "all six outputs reproduced byte-for-byte from local current bundle and pinned captures",
                   "counts": {name: len(hero[name]) for name in ["summons", "masteries", "ranks", "thresholds", "chips", "automaticEquipment", "options"]},
                   "skillTransitions": len(skill["transitions"]),
                   "materialSkillTransitions": skill["materialTransitions"], "verifiedSha256": verified,
                   "newNativeT1GroupsIncluded": [g for g in [294, 295, 296, 297] if str(g) in hero["summons"]],
                   "clientAcceptance": "pending consolidated Phase13 acceptance"}
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(summary, indent=2))


if __name__ == "__main__":
    main()

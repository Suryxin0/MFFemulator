"""Guard the committed 12.4.1 dataset without needing private bundle inputs."""

import gzip
import json
from pathlib import Path
import unittest


CONTENT = Path(__file__).parents[1] / "content/12.4.1"


class CurrentContentProvenanceTests(unittest.TestCase):
    def test_rule_tables_agree_on_current_primary_bundle(self):
        reference = self.read("higher-growth-content.json")
        expected = reference["bundleSha256"].lower()
        self.assertRegex(expected, r"^[0-9a-f]{64}$")
        names = (
            "equipment-content.json", "hero-growth-content.json", "hero-type-content.json", "hero-closure-content.json",
            "higher-growth-content.json", "skill-content.json", "story-content.json",
            "uniform-content.json", "uru-content.json", "artifact-content.json", "tutorial-content.json",
            "team-rules.json",
        )
        for name in names:
            with self.subTest(name=name):
                data = self.read(name)
                self.assertEqual("12.4.1", data["sourceVersion"])
                self.assertEqual(expected, data["bundleSha256"].lower())
        iso8 = self.read("iso8-content.json")["source"]
        self.assertEqual("12.4.1", iso8["client_version"])
        self.assertEqual(expected, iso8["bundle_sha256"].lower())
        with gzip.open(CONTENT / "item-index.json.gz", "rt", encoding="utf-8") as source:
            index = json.load(source)
        self.assertEqual("12.4.1", index["client_version"])
        self.assertEqual(expected, index["source"]["bundle_sha256"].lower())

    def test_compatibility_shapes_keep_source_and_target_distinct(self):
        startup = self.read("startup-responses.json")
        team = self.read("team-response.json")
        for source, target in ((startup["sourceClientVersion"], startup["targetClientVersion"]),
                               (team["sourceVersion"], team["targetVersion"])):
            self.assertEqual("12.4.1", target)
            self.assertEqual("12.2.0", source)

    def test_artifact_historical_weights_cover_exactly_the_current_candidates(self):
        current = self.read("artifact-content.json")
        weights = self.read("artifact-primary-weights.json")
        self.assertEqual("historical-compatibility", weights["mode"])
        self.assertEqual("12.2.0", weights["weightSourceVersion"])
        self.assertEqual(current["sourceVersion"], weights["targetVersion"])
        self.assertEqual(current["bundleSha256"], weights["bundleSha256"])
        self.assertRegex(weights["weightSourceSha256"], r"^[0-9a-f]{64}$")
        self.assertEqual(1_000_000, sum(weights["primary"].values()))
        self.assertTrue(all(weight > 0 for weight in weights["primary"].values()))
        self.assertTrue(current["items"])
        for definition in current["items"].values():
            self.assertEqual(weights["primary"].keys(), definition["primary"].keys())

    @staticmethod
    def read(name):
        return json.loads((CONTENT / name).read_bytes())

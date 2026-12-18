"""Exercise the historical weight export without the private source catalog."""

from copy import deepcopy
import sys
from pathlib import Path
import unittest

sys.path.insert(0, str(Path(__file__).parents[1] / "tools"))
from extract_artifact_compat_weights import build


class ArtifactCompatibilityExportTests(unittest.TestCase):
    def setUp(self):
        self.current = {
            "sourceVersion": "12.4.1",
            "bundleSha256": "a" * 64,
            "items": {
                "one": {"primary": {"127": {}, "129": {}}},
                "two": {"primary": {"129": {}, "127": {}}},
            },
        }
        base = {"cType": 2, "c1": 13, "c2": 1, "type": 3, "min": 0, "max": 0}
        self.old = {"partitions": {"2": {"0": {"0": {
            "groups": [{"c1": 13, "c2": 1, "start": 1, "count": 2}],
            "rows": [{}, {**base, "value": 127, "prob": 400_000},
                     {**base, "value": 129, "prob": 600_000}],
        }}}}}

    def test_export_preserves_provenance_and_weights(self):
        result = build(self.current, self.old, "b" * 64)
        self.assertEqual({127: 400_000, 129: 600_000}, result["primary"])
        self.assertEqual("12.2.0", result["weightSourceVersion"])
        self.assertEqual("12.4.1", result["targetVersion"])
        self.assertEqual("historical-compatibility", result["mode"])
        self.assertEqual("b" * 64, result["weightSourceSha256"])

    def test_mismatch_in_any_artifact_refuses_export(self):
        changed = deepcopy(self.current)
        changed["items"]["two"]["primary"]["131"] = {}
        with self.assertRaisesRegex(ValueError, "do not match every current candidate"):
            build(changed, self.old, "b" * 64)

    def test_duplicate_historical_candidates_refuse_export(self):
        self.old["partitions"]["2"]["0"]["0"]["rows"][2]["value"] = 127
        with self.assertRaisesRegex(ValueError, "do not match every current candidate"):
            build(self.current, self.old, "b" * 64)

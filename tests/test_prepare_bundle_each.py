import base64
import hashlib
import io
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

from tools.prepare_bundle_each import CURRENT_BUNDLE_SHA256, decode_catalog, prepare, verify_zip


class BundleEachPreparationTests(unittest.TestCase):
    def fixture(self):
        raw = b"UnityFS\0current-test-resource"
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as archive:
            archive.writestr("anim_test", raw)
        zipped = buffer.getvalue()
        digest = hashlib.md5(raw).hexdigest().upper()
        table = "NAME\tHASH\tSIZE\tZIP_SIZE\tSIMPLE_HASH\n"
        table += f"anim_test\t{digest}\t{len(raw)}\t{len(zipped)}\t{digest}\n"
        encoded = base64.b64encode(table.encode("utf-16-le"))
        return encoded, zipped

    def test_current_table_decodes_and_rejects_other_source_versions(self):
        encoded, _ = self.fixture()
        catalog = decode_catalog(encoded, CURRENT_BUNDLE_SHA256)
        self.assertEqual(["anim_test"], list(catalog["entries"]))
        with self.assertRaises(ValueError):
            decode_catalog(encoded, "old-version")

    def test_duplicate_asset_identity_is_rejected(self):
        encoded, _ = self.fixture()
        text = base64.b64decode(encoded).decode("utf-16-le")
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            decode_catalog(base64.b64encode((text + text.splitlines()[1] + "\n").encode("utf-16-le")),
                           CURRENT_BUNDLE_SHA256)

    def test_import_has_verified_manifest_and_is_idempotent(self):
        encoded, zipped = self.fixture()
        catalog = decode_catalog(encoded, CURRENT_BUNDLE_SHA256)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "download"
            source.mkdir()
            filename = catalog["entries"]["anim_test"]["hash"] + ".zip"
            (source / filename).write_bytes(zipped)
            out = root / "prepared"
            result = prepare(catalog, out, source, ("anim_test",))
            self.assertEqual(1, result["servedCount"])
            self.assertEqual([], result["failures"])
            self.assertEqual(zipped, (out / filename).read_bytes())
            self.assertEqual(1, prepare(catalog, out, names=("anim_test",))["servedCount"])

    def test_404_cache_is_not_published(self):
        encoded, _ = self.fixture()
        catalog = decode_catalog(encoded, CURRENT_BUNDLE_SHA256)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            filename = catalog["entries"]["anim_test"]["hash"] + ".zip"
            (root / filename).write_bytes(b"Not found\n")
            result = prepare(catalog, root / "prepared", root, ("anim_test",))
            self.assertEqual(0, result["servedCount"])
            self.assertEqual(1, len(result["failures"]))

    def test_zip_bytes_and_member_hash_must_both_match(self):
        encoded, zipped = self.fixture()
        row = decode_catalog(encoded, CURRENT_BUNDLE_SHA256)["entries"]["anim_test"]
        self.assertEqual(hashlib.sha256(zipped).hexdigest(), verify_zip(zipped, row))
        with self.assertRaises(ValueError):
            verify_zip(zipped + b"trailing", row)
        with self.assertRaises(ValueError):
            verify_zip(zipped, {**row, "hash": "0" * 32})

    def test_corrupt_prepared_resource_is_reported_and_not_published(self):
        encoded, _ = self.fixture()
        catalog = decode_catalog(encoded, CURRENT_BUNDLE_SHA256)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            filename = catalog["entries"]["anim_test"]["hash"] + ".zip"
            bad = b"Not found\n"
            (root / filename).write_bytes(bad)
            (root / "manifest.json").write_text(json.dumps({filename: filename}), encoding="utf-8")
            result = prepare(catalog, root)
            self.assertEqual(0, result["servedCount"])
            self.assertEqual(1, len(result["failures"]))
            self.assertEqual({}, json.loads((root / "manifest.json").read_text()))
            self.assertEqual(bad, (root / filename).read_bytes())
            self.assertEqual(1, len(list(root.glob("manifest.json.before-*"))))

    def test_separate_name_batches_preserve_only_verified_previous_resources(self):
        encoded, zipped = self.fixture()
        catalog = decode_catalog(encoded, CURRENT_BUNDLE_SHA256)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            filename = catalog["entries"]["anim_test"]["hash"] + ".zip"
            (root / filename).write_bytes(zipped)
            # A second selected asset has no ZIP. Earlier verified assets must stay.
            catalog["entries"]["anim_second"] = {
                **catalog["entries"]["anim_test"], "name": "anim_second", "hash": "0" * 32}
            result = prepare(catalog, root, names=("anim_second",))
            self.assertEqual(1, result["servedCount"])
            self.assertEqual(1, len(result["failures"]))
            (root / filename).write_bytes(b"Not found\n")
            result = prepare(catalog, root, names=("anim_second",))
            self.assertEqual(0, result["servedCount"])
            self.assertEqual(2, len(result["failures"]))


if __name__ == "__main__":
    unittest.main()

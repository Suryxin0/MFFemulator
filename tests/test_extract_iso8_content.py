import gzip
import importlib.util
import json
from pathlib import Path
import unittest


ROOT = Path(__file__).parents[1]
SOURCE = ROOT / "content/12.4.1"
spec = importlib.util.spec_from_file_location("iso8_extract", ROOT / "tools/extract_iso8_content.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class Iso8ExtractionTests(unittest.TestCase):
    def load(self):
        return json.loads((SOURCE / "iso8-content.json").read_bytes())

    def test_current_catalog_and_shared_item_index_agree(self):
        catalog = self.load()
        module.validate(catalog)
        self.assertEqual("12.4.1", catalog["source"]["client_version"])
        with gzip.open(SOURCE / "item-index.json.gz", "rt", encoding="utf-8") as stream:
            item_index = {str(row["item_id"]): row for row in json.load(stream)["items"]}
        for key, configured in catalog["items"].items():
            self.assertEqual(
                {field: item_index[key][field] for field in ("item_id", "item_type", "grade", "max_stack", "sell_price")},
                {field: configured[field] for field in ("item_id", "item_type", "grade", "max_stack", "sell_price")},
            )

    def test_probability_and_current_grade_ladder_are_validated_not_inferred(self):
        catalog = self.load()
        catalog["set_changes"]["1"][0]["weight"] -= 1
        with self.assertRaisesRegex(ValueError, "set distribution"):
            module.validate(catalog)
        catalog = self.load()
        del catalog["items"]["20001001"]
        with self.assertRaisesRegex(ValueError, "grade ladder"):
            module.validate(catalog)

    def test_duplicate_source_multimap_keys_do_not_overwrite(self):
        with self.assertRaisesRegex(ValueError, "multimap"):
            module._multimap({"keys": [1, 1], "counts": [1, 1], "values": [{}, {}]})

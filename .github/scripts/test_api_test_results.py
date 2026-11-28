import json
from collections import Counter
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from api_test_results import LIST_HEADER, load_shards, read_inventory, read_trx, verify


class ApiTestResultsTests(unittest.TestCase):
    def setUp(self):
        self.shards = {str(i): [f"Test.Class{i}"] for i in range(1, 5)}
        self.inventory = Counter({f"Test.Class{i}.Example": 1 for i in range(1, 5)})
        self.reports = {
            key: ([(names[0] + ".Example", names[0], "Passed", 1.0)], 1.0)
            for key, names in self.shards.items()
        }

    def test_theory_names_preserve_unicode_and_duplicate_count(self):
        name = 'Test.Class1.Example(value: "a\u2028b")'
        with TemporaryDirectory() as directory:
            path = Path(directory) / "inventory.txt"
            path.write_text("VSTest\n\n" + LIST_HEADER + "\n    " + name + "\n    " + name + "\n", encoding="utf-8")
            theory = read_inventory(path)
        self.assertEqual(Counter({name: 2}), theory)
        del self.inventory["Test.Class1.Example"]
        self.inventory.update(theory)
        cases = [(name, "Test.Class1", "Passed", 1.0)] * 2
        self.reports["1"] = (cases, 1.0)
        verify(self.inventory, self.shards, self.reports)
        cases.pop()
        with self.assertRaisesRegex(ValueError, "未実行"):
            verify(self.inventory, self.shards, self.reports)

    def test_duplicate_class_is_rejected_even_within_one_shard(self):
        self.shards["2"].append("Test.Class2")
        with TemporaryDirectory() as directory:
            path = Path(directory) / "api-shards.json"
            path.write_text(json.dumps(self.shards), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "クラス重複"):
                load_shards(path)

    def test_unclassified_and_stale_classes_are_rejected(self):
        del self.inventory["Test.Class1.Example"]
        self.inventory["Test.NewClass.Example"] = 1
        with self.assertRaisesRegex(ValueError, r"未分類 .*NewClass.*未発見 .*Class1"):
            verify(self.inventory, self.shards, self.reports)

    def test_empty_inventory_and_zero_result_trx_are_rejected(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / "empty.txt"
            path.write_text(LIST_HEADER + "\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "列挙されません"):
                read_inventory(path)
            trx = Path(directory) / "empty.trx"
            trx.write_text('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010" />', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "結果がありません"):
                read_trx(trx)

    def test_skipped_shard_cannot_satisfy_verification(self):
        del self.reports["2"]
        with self.assertRaisesRegex(ValueError, "TRXが揃っていません"):
            verify(self.inventory, self.shards, self.reports)

    def test_duplicate_execution_and_wrong_assignment_are_rejected(self):
        original = self.reports["2"][0]
        self.reports["2"] = (original * 2, 2.0)
        with self.assertRaisesRegex(ValueError, "余分"):
            verify(self.inventory, self.shards, self.reports)
        self.reports["2"] = self.reports["1"]
        with self.assertRaisesRegex(ValueError, "対象外クラス"):
            verify(self.inventory, self.shards, self.reports)

    def test_failed_or_skipped_case_cannot_satisfy_verification(self):
        for outcome in ("Failed", "NotExecuted"):
            with self.subTest(outcome=outcome):
                self.reports["2"] = ([("Test.Class2.Example", "Test.Class2", outcome, 1.0)], 1.0)
                with self.assertRaisesRegex(ValueError, "成功していない"):
                    verify(self.inventory, self.shards, self.reports)

import json
from collections import Counter
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from api_test_results import load_shards, read_inventory, read_trx, verify


def inventory_json(*cases):
    return json.dumps({
        "version": "1.0",
        "testContainers": [{"assemblyPath": "/runner/Monetail.Api.Tests.dll", "tests": cases}],
    })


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
            path = Path(directory) / "inventory.json"
            path.write_text(inventory_json({"displayName": name, "uid": "1"}, {"displayName": name, "uid": "2"}),
                            encoding="utf-8")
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
            path = Path(directory) / "inventory.json"
            with self.assertRaises(FileNotFoundError):
                read_inventory(path)
            path.write_text(inventory_json(), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "列挙されません"):
                read_inventory(path)
            trx = Path(directory) / "empty.trx"
            trx.write_text('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010" />', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "結果がありません"):
                read_trx(trx)

    def test_malformed_or_incomplete_inventory_is_rejected(self):
        for text, error in (
            ('{"version":', "Expecting value"),
            ('{"version":"1.0","version":"1.0"}', "重複キー"),
            ('{"version":"1.0","other":NaN}', "不正な値"),
            ('{"version":"2.0"}', "JSON形式"),
            ('{"version":"1.0"}', "1つのテストアセンブリ"),
            (inventory_json().replace("Monetail.Api.Tests.dll", "Another.dll"), "アセンブリが一致しません"),
            (inventory_json().replace(', "tests": []', ""), "列挙されません"),
            (inventory_json(None), "ケース形式"),
            (inventory_json({"uid": "1"}), "表示名またはケースID"),
            (inventory_json({"displayName": "Test.Class1.Example", "uid": 1}), "表示名またはケースID"),
            (inventory_json({"displayName": "Test.Class1.Example", "uid": "1"},
                            {"displayName": "Test.Class1.Other", "uid": "1"}), "重複ケースID"),
        ):
            with self.subTest(error=error), TemporaryDirectory() as directory:
                path = Path(directory) / "inventory.json"
                path.write_text(text, encoding="utf-8")
                with self.assertRaisesRegex(ValueError, error):
                    read_inventory(path)

    def test_duplicate_trx_ids_are_rejected(self):
        definition = '<UnitTest id="1"><TestMethod className="Test.Class1" /></UnitTest>'
        result = '<UnitTestResult testId="1" testName="Test.Class1.Example" outcome="Passed" duration="00:00:01" />'
        with TemporaryDirectory() as directory:
            path = Path(directory) / "api-1.trx"
            for definitions, results, message in ((definition * 2, result, "ケース定義"),
                                                   (definition, result * 2, "実行結果")):
                with self.subTest(message=message):
                    path.write_text('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
                                    f"<TestDefinitions>{definitions}</TestDefinitions><Results>{results}</Results></TestRun>",
                                    encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, message + "に重複ID"):
                        read_trx(path)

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

    def test_equal_count_cannot_hide_a_missing_case(self):
        self.reports["1"] = ([("Test.Class1.Other", "Test.Class1", "Passed", 1.0)], 1.0)
        with self.assertRaisesRegex(ValueError, r"未実行 .*Example.*余分 .*Other"):
            verify(self.inventory, self.shards, self.reports)

    def test_failed_or_skipped_case_cannot_satisfy_verification(self):
        for outcome in ("Failed", "NotExecuted"):
            with self.subTest(outcome=outcome):
                self.reports["2"] = ([("Test.Class2.Example", "Test.Class2", outcome, 1.0)], 1.0)
                with self.assertRaisesRegex(ValueError, "成功していない"):
                    verify(self.inventory, self.shards, self.reports)

"""APIの固定分割のフィルター、TRX集計、全ケースの照合。"""

import argparse
from collections import Counter
from datetime import datetime
import json
from pathlib import Path
import xml.etree.ElementTree as ET


SHARDS = ("1", "2", "3", "4")
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
TABLE = Path(__file__).resolve().parents[2] / "tests/Monetail.Api.Tests/api-shards.json"


def load_shards(path=TABLE):
    shards = json.loads(path.read_text(encoding="utf-8"))
    if set(shards) != set(SHARDS):
        raise ValueError("API分割表には1～4のジョブが必要です。")
    if any(not isinstance(names, list) or not names for names in shards.values()):
        raise ValueError("API分割表に空のジョブがあります。")
    counts = Counter(name for names in shards.values() for name in names)
    duplicates = sorted(name for name, count in counts.items() if count > 1)
    if duplicates:
        raise ValueError("API分割表のクラス重複: " + ", ".join(duplicates))
    return shards


def unique_json_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"APIテスト一覧のJSONに重複キーがあります: {key}")
        result[key] = value
    return result


def reject_json_constant(value):
    raise ValueError(f"APIテスト一覧のJSONに不正な値があります: {value}")


def read_inventory(path):
    document = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_json_object,
                          parse_constant=reject_json_constant)
    if not isinstance(document, dict) or document.get("version") != "1.0":
        raise ValueError("APIテスト一覧のJSON形式が不正です。")
    containers = document.get("testContainers")
    if not isinstance(containers, list) or len(containers) != 1 or not isinstance(containers[0], dict):
        raise ValueError("APIテスト一覧には1つのテストアセンブリが必要です。")
    container = containers[0]
    assembly = container.get("assemblyPath")
    if not isinstance(assembly, str) or Path(assembly.replace("\\", "/")).name != "Monetail.Api.Tests.dll":
        raise ValueError("APIテスト一覧のテストアセンブリが一致しません。")
    tests = container.get("tests")
    if not isinstance(tests, list) or not tests:
        raise ValueError("APIテストが列挙されませんでした。")
    names = Counter()
    ids = set()
    for test in tests:
        if not isinstance(test, dict):
            raise ValueError("APIテスト一覧のケース形式が不正です。")
        name, uid = test.get("displayName"), test.get("uid")
        if not isinstance(name, str) or not name.strip() or not isinstance(uid, str) or not uid.strip():
            raise ValueError("APIテスト一覧の表示名またはケースIDが不正です。")
        if uid in ids:
            raise ValueError(f"APIテスト一覧に重複ケースIDがあります: {uid}")
        ids.add(uid)
        names[name] += 1
    return names


def case_class(name):
    return name.partition("(")[0].rsplit(".", 1)[0]


def read_trx(path):
    root = ET.parse(path).getroot()
    classes = {}
    for test in root.findall("t:TestDefinitions/t:UnitTest", NS):
        test_id = test.attrib["id"]
        if test_id in classes:
            raise ValueError(f"{path.name} のケース定義に重複IDがあります: {test_id}")
        classes[test_id] = test.find("t:TestMethod", NS).attrib["className"]
    results = []
    executed = set()
    for result in root.findall("t:Results/t:UnitTestResult", NS):
        attrs = result.attrib
        test_id = attrs["testId"]
        if test_id in executed:
            raise ValueError(f"{path.name} の実行結果に重複IDがあります: {test_id}")
        executed.add(test_id)
        hours, minutes, seconds = map(float, attrs["duration"].split(":"))
        duration = hours * 3600 + minutes * 60 + seconds
        results.append((attrs["testName"], classes[test_id], attrs["outcome"], duration))
    if not results:
        raise ValueError(f"{path.name} にAPIテスト結果がありません。")
    times = root.find("t:Times", NS).attrib
    elapsed = (datetime.fromisoformat(times["finish"]) - datetime.fromisoformat(times["start"])).total_seconds()
    return results, elapsed


def compare_classes(inventory, shards):
    discovered = {case_class(name) for name in inventory}
    classified = {name for names in shards.values() for name in names}
    missing, extra = sorted(discovered - classified), sorted(classified - discovered)
    if missing or extra:
        raise ValueError(f"APIクラスの分類不一致。未分類 {missing}、未発見 {extra}")


def verify(inventory, shards, reports):
    compare_classes(inventory, shards)
    if set(reports) != set(shards):
        raise ValueError("API分割ジョブのTRXが揃っていません。")
    for shard, names in shards.items():
        classes = set(names)
        expected = Counter({(name, case_class(name)): count for name, count in inventory.items() if case_class(name) in classes})
        results, _ = reports[shard]
        if any(cls not in classes for _, cls, _, _ in results):
            raise ValueError(f"API分割{shard}に対象外クラスが含まれています。")
        if any(outcome != "Passed" for _, _, outcome, _ in results):
            raise ValueError(f"API分割{shard}に成功していないケースがあります。")
        actual = Counter((name, cls) for name, cls, _, _ in results)
        missing, extra = expected - actual, actual - expected
        if missing or extra:
            raise ValueError(f"API分割{shard}のケース不一致。未実行 {list(missing.items())[:5]}、余分 {list(extra.items())[:5]}")


def summarize(results):
    seconds_by_class = Counter()
    cases_by_class = Counter()
    outcomes = Counter()
    slow = []
    for name, cls, outcome, seconds in results:
        seconds_by_class[cls] += seconds
        cases_by_class[cls] += 1
        outcomes[outcome] += 1
        slow.append((seconds, name))

    print("## APIテスト実行時間\n")
    print(", ".join(f"{key} {count}" for key, count in sorted(outcomes.items())))
    print("\n| クラス | 件数 | ケース時間の合計（秒） |")
    print("| --- | ---: | ---: |")
    for name, seconds in seconds_by_class.most_common():
        print(f"| `{name}` | {cases_by_class[name]} | {seconds:.2f} |")
    print("\n並列実行を含むため、ケース時間の合計はジョブの経過時間と異なります。")
    print("\n### 時間の長い20ケース\n")
    for seconds, name in sorted(slow, reverse=True)[:20]:
        safe_name = name.replace("`", "&#96;").replace("\n", " ").replace("\r", " ")
        print(f"- {seconds:.2f}秒 `{safe_name}`")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("filter").add_argument("shard", choices=SHARDS)
    commands.add_parser("summary").add_argument("path", type=Path)
    commands.add_parser("verify").add_argument("directory", type=Path)
    args = parser.parse_args()
    if args.command == "filter":
        print("\n".join(load_shards()[args.shard]))
    elif args.command == "summary":
        summarize(read_trx(args.path)[0])
    else:
        shards = load_shards()
        directory = args.directory
        print("## API分割ジョブの結果\n")
        print("| 分割 | 件数 | TRX経過時間（秒） |")
        print("| --- | ---: | ---: |")
        reports = {}
        for shard in shards:
            folder = directory / f"api-test-results-{shard}"
            results, elapsed = reports[shard] = read_trx(folder / f"api-{shard}.trx")
            print(f"| {shard} | {len(results)} | {elapsed:.2f} |")
        print()
        inventory = read_inventory(directory / "api-test-results-1/inventory.json")
        summarize([case for results, _ in reports.values() for case in results])
        verify(inventory, shards, reports)
        print(f"\n全 {inventory.total()} ケースが分割前の一覧と一致しました。")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, ET.ParseError) as error:
        raise SystemExit(str(error)) from error

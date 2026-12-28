#!/usr/bin/env bash
set -euo pipefail

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
project=src/Monetail.Api
ef_args=(--project "$project" --context ApiDbContext --configuration Debug --no-build)

dotnet tool restore
dotnet build "$project" --configuration Debug

# 接続設定がなくても起動でき、存在しないDBへフォールバックしない。
unset ConnectionStrings__Monetail
dotnet ef dbcontext info "${ef_args[@]}" --json > "$work/info.json"
ConnectionStrings__Monetail="Data Source=$work/absent.db" \
    dotnet ef dbcontext info "${ef_args[@]}" --json > "$work/absent.json"
cmp "$work/info.json" "$work/absent.json"
test -z "$(find "$work" -name 'absent.db*' -print)"

# 正常なSQLiteファイルを設定しても設計時の接続先にはしない。
python3 - "$work/existing.db" <<'PY'
import sqlite3
import sys

with sqlite3.connect(sys.argv[1]) as database:
    database.executescript("CREATE TABLE marker(value TEXT); INSERT INTO marker VALUES ('preserve');")
PY
sha256sum "$work/existing.db" > "$work/existing.sha256"
export ConnectionStrings__Monetail="Data Source=$work/existing.db"
dotnet ef dbcontext info "${ef_args[@]}" --json > "$work/existing.json"
cmp "$work/info.json" "$work/existing.json"
dotnet ef dbcontext script "${ef_args[@]}" --output "$work/design.sql"
sha256sum --check "$work/existing.sha256"
test -z "$(find "$work" -name 'existing.db-*' -print)"

# モデル由来のSQLは比較のためメモリ内でのみ評価し、実行時は通常の初期化CLIを通す。
ConnectionStrings__Monetail="Data Source=$work/runtime.db" \
    dotnet run --project "$project" --configuration Debug --no-build --no-launch-profile -- initialize-db > "$work/initialize.log" 2>&1 ||
    { cat "$work/initialize.log"; exit 1; }
python3 - "$work" <<'PY'
import json
from pathlib import Path
import sqlite3
import sys

work = Path(sys.argv[1]).resolve()
info = json.loads((work / "info.json").read_text())
assert info["type"] == "Monetail.Api.Persistence.ApiDbContext", info
assert info["providerName"] == "Microsoft.EntityFrameworkCore.Sqlite", info
assert info["dataSource"] == ":memory:", info

runtime_uri = (work / "runtime.db").as_uri() + "?mode=ro"
with sqlite3.connect(":memory:") as design, sqlite3.connect(runtime_uri, uri=True) as runtime:
    design.executescript((work / "design.sql").read_text())
    schema_query = "SELECT type, name, tbl_name, sql FROM sqlite_schema ORDER BY type, name"
    schema = runtime.execute(schema_query).fetchall()
    assert schema == design.execute(schema_query).fetchall(), "設計時と実行時のDB構造が一致しません。"
    names = {row[1] for row in schema}
    assert {"AspNetUserPasskeys", "OpenIddictApplications", "OpenIddictTokens", "ledger_receipts", "ledger_payment_memos"} <= names
    assert "__EFMigrationsHistory" not in names
    for query in ("SELECT * FROM tax_categories ORDER BY code", "SELECT * FROM OpenIddictApplications ORDER BY Id"):
        rows = runtime.execute(query).fetchall()
        assert rows and rows == design.execute(query).fetchall(), query
print(f"設計時と実行時のSQLite構造 {len(schema)} 項目・初期データが一致しました。")
PY

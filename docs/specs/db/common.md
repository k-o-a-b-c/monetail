# 共通DB仕様

新APIの認証・業務DBに共通する保存構成の正本。対象固有の型、表記、キー、制約、既定値は各DB正本を優先する。

## 保存構成

- [API構成](../../architecture-api.md#認証ライブラリとdb)に従い、アプリごとに独立した単一SQLite DBを用いる。認証から家計簿・人物への外部キーを設けない。業務側からの認証ID参照は各物理仕様に従う。
- 認証・OAuthの標準モデルは採用版のIdentity・OpenIddictを使用する。認証用の独自表と業務表は別に管理する。
- SQLiteのTEXT・INTEGER・BLOB等の物理型、NULL許容、比較、値域は各表の定義に従う。API通信のUUID・日時・金額の表現を、そのままDBの表記に変更することは要求しない。
- Identity・OpenIddictの標準表・標準列は採用版の命名を維持する。

## 命名規則

Monetail独自の認証・業務テーブル名と列名は小文字のsnake_caseとする（例: `auth_sessions`、`ledger_receipts`、`auth_user_id`、`created_at_utc`）。標準ライブラリが定義する表・列はそのままとし、標準表に追加するMonetail独自の列はsnake_caseとする。独自表から標準表への外部キーは参照先の標準列名を維持する。C#の型・プロパティ名はPascalCase、APIのJSONプロパティ名はcamelCaseとし、DBの物理名とは区別する。EF Core標準のマッピング設定を用い、命名変換だけを目的とした外部ライブラリを追加しない。既存の表・列の意味、キー、参照関係、制約は変更しない。

### 主キー・外部キーの列名

独自エンティティ自身のID列は `id` とし、参照先のID列は `<参照対象>_id` とする（例: `ledger_id`、`person_id`、`payment_method_id`）。同じ参照先に複数の役割がある場合は `owner_person_id`、`from_payment_method_id`、`created_by_auth_user_id` 等の役割を示す名前とする。家計簿単位のエンティティでは既存の複合主キーを `(ledger_id, id)` とし、参照元の `(ledger_id, <参照対象>_id)` から参照先の `(ledger_id, id)` へ複合外部キーを設定する。命名の統一を理由として単独キー・複合キーの構成、一意性の範囲、削除動作を変更しない。関連表、アカウント単位の管理行、要求IDをキーとする再送記録、ハッシュキー、税区分コード等は既存の意味を示すキー名を維持し、不要な `id` 列を追加しない。標準ライブラリの表・列は標準のままとする。

### 制約名・索引名・トリガー名

EF Coreや標準ライブラリが自動生成する名前は標準のままとし、命名だけを目的とする明示設定を追加しない。Monetailが明示的に付ける名前はASCIIの小文字snake_case、63バイト以内とし、対象テーブルと条件・用途が識別できる名前を用いる。

| 種類 | 命名規則 | 例 |
| --- | --- | --- |
| 主キー | `pk_<table>` | `pk_ledgers` |
| 外部キー | `fk_<table>_<reference>` | `fk_ledger_people_ledger` |
| 一意制約 | `uq_<table>_<target>` | `uq_ledger_people_name` |
| 通常索引 | `ix_<table>_<purpose>` | `ix_ledger_receipts_transaction` |
| 一意索引 | `ux_<table>_<target>` | `ux_ledger_categories_name` |
| CHECK制約 | `ck_<table>_<condition>` | `ck_ledger_transfers_amount` |
| トリガー（将来明示承認された場合） | `trg_<table>_<purpose>` | `trg_example_purpose` |

制約と索引の種類・列構成・条件・一意性・削除動作は各DB正本に従う。名前の統一を理由とする制約や索引の追加・削除は行わない。

## UUIDの保存

Monetail独自のUUID（認証ID、業務ID、参照ID、要求ID、更新版・順序版）はSQLiteのTEXTにハイフン付き36文字の標準D形式で保存する。C#ではGuidを基本とし、[Microsoft.Data.Sqliteの標準マッピング](https://learn.microsoft.com/ja-jp/dotnet/standard/data/sqlite/types)を優先する。NULL許容は各列の仕様に従う。UUIDの大文字・小文字は採用版の標準マッピングに揃え、同じキーのPK・FK・照合パラメーターで表記が混在しないようにする。Identity・OpenIddictの標準モデルと非UUIDの識別子・トークン等の固有形式は維持する。文字列型の認証IDを参照する場合も参照元・参照先で同じ保存表記を使用する。

UUID値と生成バージョン、DBの一意性・参照制約、IDによる順序・ページングの契約を維持する。APIの入出力は[共通UUID契約](../api/common/validation.md#uuid)に従い、出力の小文字D形式はDBの表記と区別する。

## 日付・時刻・日時の保存

[Microsoft.Data.Sqliteの標準マッピング](https://learn.microsoft.com/ja-jp/dotnet/standard/data/sqlite/types)を使用し、独自の文字列形式への変換は行わない。NULL許容は各列に従う。

| 意味 | C#型 | SQLite型 | 保存形式 |
| --- | --- | --- | --- |
| 暦日 | DateOnly | TEXT | yyyy-MM-dd |
| 取引日時 | DateTime（Unspecified） | TEXT | yyyy-MM-dd HH:mm:ss（秒精度） |
| UTC日時（監査・認証等） | DateTime（Utc） | TEXT | yyyy-MM-dd HH:mm:ss.FFFFFFF（標準の可変小数秒） |
| 時刻のみ（必要な列がある場合） | TimeOnly | TEXT | HH:mm:ss.fffffff |

取引日時は時差変換せず、入力日時の暦日部分を業務上の日付とする。秒精度・オフセットなしという業務契約を維持する。UTC日時はUTCで保存し、読取時もUTCとして扱う。SQLiteのTEXTはDateTime.Kindを保持しないため、UTC列の読取で必要なKindの設定は行うが、保存文字列の独自形式は設けない。標準ライブラリ固有の保存モデルは維持する。APIの日時表現は[共通API契約](../api/common/validation.md#日付日時)に従い、DBの形式と区別する。

## 数値・真偽値の保存

[Microsoft.Data.Sqliteの標準マッピング](https://learn.microsoft.com/ja-jp/dotnet/standard/data/sqlite/types)に従う。列ごとの値域・NULL許容・既定値・物理制約は各DB正本に従う。

| 用途 | C#型 | SQLite型 | 保存方法 |
| --- | --- | --- | --- |
| レシート・振替の金額、数量、表示順等 | int（Int32） | INTEGER | 整数 |
| 残高・評価額等 | long（Int64） | INTEGER | 整数 |
| 税率・率値引等 | decimal（Decimal） | TEXT | 標準の十進表記 |
| 真偽値 | bool | INTEGER | false=0、true=1 |

Decimalの精度を保持し、REALへの変換・保存のための丸め・小数部末尾ゼロ除去等の独自変換を行わない。比較・計算はDecimal値として扱い、TEXTの字句順や表記の一致に依存しない。数値の0とNULLは区別する。Int32・Int64の使い分け・業務上の値域・既存の確定済み物理制約を維持する。SQLiteの型アフィニティだけではC#型の値域・業務制約を保証しない。APIの数値表現・入力検証・同値判定は[共通API契約](../api/common/validation.md)に従う。

## 列挙型の保存

Monetail独自の業務列挙型はC#のenumとし、EF Core標準の `HasConversion<string>()` でSQLiteのTEXTに定義済みのenumメンバー名を保存する。保存名称の大小文字は定義に従い、未定義値や数値文字列を許可しない。NULL許容・許容メンバー・既存のCHECKによる許容値制限を維持する。永続化用の数値割当は設けない。業務上の表示順・権限・計算は保存文字列の辞書順やenumの宣言順に依存させない。保存名称の変更はDB契約の変更として扱う。

APIの列挙値の文字列表現は[共通API契約](../api/common/validation.md#json列挙値)に従う。DBの保存値とAPIの入力許容形式は区別する。Identity・OpenIddictの標準保存モデル、税区分等のマスタ参照コード、操作種別や認証用途等の識別用文字列コードはこの変更の対象外とする。

## ハッシュの保存

アプリ独自のセッション識別子・認証招待コード・家計簿招待トークン・認証／業務の成功再送記録に用いるSHA-256ハッシュは、32バイトの生のダイジェストを `BLOB NOT NULL`（C# `byte[]`）で保持する。16進数やBase64への文字列変換を保存のために行わない。照合はバイト列の値で行う。ハッシュの入力と正規化、秘密値の扱いは各契約に従う。Identity・OpenIddictの標準保存モデルやDBに保存しないカーソル、HTTP上の表現は変更対象としない。

## 既定値と初期値

Monetail独自の列では、UUID・更新版・順序版、作成・更新日時、表示順、仮登録フラグ、評価額属性等の初期値をC#の作成処理で設定し、同じ値のDB DEFAULTを重複して設けない。業務契約で定義された値・採番・設定時点を維持する。任意項目を未設定とする場合はNULLを使用し、冗長な `DEFAULT NULL` は指定しない。必須列のNOT NULLを維持する。

セキュリティ上の例外として、独自のアカウント有効状態 `AspNetUsers.is_enabled` はC#のbool初期値falseとDBの `DEFAULT 0` を維持する。有効化は認証APIの確定契約に従う。Identity・OpenIddictの標準モデル・既定値と、確定済みの初期マスタデータは変更しない。画面の入力初期値・APIの必須項目・省略時の意味は各仕様に従い、DB DEFAULTでAPIの入力検証を代替しない。

## 整合性

- FK・削除動作・NULL・一意性・値域は各テーブルの確定制約に従う。家計簿内の業務参照は対象の複合FK等で所属を保証する。認証・業務の成功再送記録は分離する。
- DBの物理制約と[APIの入力検証](../api/common/validation.md)の役割を区別する。
- 更新版・監査列・成功再送記録の保存範囲・変更時点は対象機能のDB仕様と[原子性](../api/common/concurrency.md)・[再送](../api/common/retries.md)に従う。認証固有の条件は[認証API](../api/README.md#auth-api)を適用する。
- DB実装規約は[DB設計Skill](../../../.agents/skills/monetail-db-design/SKILL.md)を参照する。

### 更新版・順序版の生成と照合

Monetail独自の更新版・順序版は、[更新版・原子性のAPI契約](../api/common/concurrency.md)と各機能の変更条件に従い、対象操作を担当するC#処理でUUID v4を明示的に生成・設定する。DB DEFAULT・トリガー・SaveChangesの一律自動生成処理（Interceptor等）は設けない。属性版と順序版の独立性、子データの変更に伴う親の版更新、無変更時の版保持、監査列の更新条件を維持する。楽観的排他にはEF CoreのConcurrency Tokenを優先し、集合・複数行に必要な書込トランザクション内の要求版照合・条件更新を代替しない。Identity・OpenIddict固有のConcurrencyStamp等の標準動作は変更しない。

### 表示順管理

- 家計簿はアカウント単位、人物・科目は家計簿単位、支払方法は所有者単位で、順位値 `display_order` はC#のInt32で管理し、通常の書込では非負の値を設定する。取得時は各単位内で `display_order` 昇順、同値の場合は対象IDの[UUIDの保存](#uuidの保存)による文字列昇順とする。欠番・同順位は許容する。
- マスタおよびレシート明細の `display_order` は INTEGER NOT NULL とし、整数型・非負・Int32範囲のCHECKや順位のUNIQUE制約は設けない。通常の採番・並び替えはC#で管理し、オーバーフローを防ぐ。明細の採番・並び順はレシートAPIに従う。
- 新規行は書込トランザクション内で、有効期間外を含む対象単位の全行の最大値に1を加えた値（0件なら0）を設定する。最大値がInt32上限なら末尾への追加を拒否する。家計簿の新規作成・招待による新規参加も同じ規則に従う。成功済みの作成要求の再送には新規採番を行わない。
- 実際にIDの順序を変更する場合は要求配列の順に0から連番を設定する。削除・参加解除時は残った行の順位値を詰めず、同順の保存や属性編集では順位値を変更しない。順序版の照合・更新は各機能のAPI正本に従う。

### 文字列の照合順序

Monetail独自表の文字列照合はSQLiteの既定のBINARYを用い、同じ動作を得るだけの `COLLATE BINARY`・`UseCollation("BINARY")` の明示設定は行わない。名前の一意性は保存用フリーテキストの共通契約で正規化した値の完全一致で判定し、大小文字・全半角・Unicode正規化の差を同一視しない。一意性の範囲は各DB正本に従う。履歴の完全一致・重複除去・IDや日時等の順序も各API契約に従う。

部分一致検索には[検索用正規化](../api/common/validation.md#検索用正規化)を適用し、保存値や一意性判定には適用しない。SQLiteのNOCASE・独自照合関数を導入しない。標準認証モデルの照合・正規化設定は維持する。BINARY指定の表記を維持するためのDB初期化時のDDL書換処理は設けない。

### 索引の構成

PK・UNIQUEの実現に必要な索引と、EF CoreのFK索引生成規約を基本とする。確定済みの一意性、登録コードの部分一意索引とその適用条件、各DB正本のレシート・振替の日時順検索、マスタ・明細の表示順に必要な索引を維持する。標準ライブラリの索引は変更しない。

通常索引の列が既存PK・UNIQUE・複合索引の先頭列と重複し、照合順序・並び順・部分索引条件・検索用途が同等なら、原則として重複索引は設けない。部分一意索引による対象行の限定や異なる列順の検索は単純な重複とみなさない。将来の検索を想定した先回りの索引は追加しない。具体的な非一意索引の追加・削減は、実際のEF生成SQLとSQLiteの生成スキーマ・`EXPLAIN QUERY PLAN`・代表データでの性能測定に基づいて判断し、必要性と検証結果を記録する。確定済みの制約、検索結果・並び順・ページング契約は変更しない。

### 外部キーの削除動作

独立した業務・認証データへの参照は `ON DELETE RESTRICT` を原則とし、参照が残る間の削除を禁止する。親と一体で独立した保存寿命を持たない子には `ON DELETE CASCADE` を用いる。Monetail独自表では、レシート内部のグループ→レシート、明細→グループ、明細対象人物の関連行→明細、および既存の認証管理メモ→アカウントがCASCADEの対象。その他の確定済みFKの削除動作は維持し、新たなSET NULLは採用しない。Identity・OpenIddictの標準設定も維持する。

CASCADEはAPIによる認可、更新版照合、業務上の削除可否、成功再送記録・トランザクション等を代替しない。レシート内で明細を移動するときは移動先を作成または確定し、明細の参照先変更をDB上で完了してから不要となった元グループを削除する。これらは同じ書込トランザクション内で実施する。個別契約は各DB正本に従う。

### 独自トリガー

Monetail独自のDBトリガーは設けない。支払方法の所有者変更禁止はAPI・C#の更新処理で保証し、税率履歴の同一区分内の期間重複禁止は全履歴同期CLIで、書込権を確保したトランザクション内の最新状態と希望状態の検証により保証する。所有者の必須性・複合FK、税率履歴のPK・FK・期間の前後関係等の確定済みDB制約は維持する。直接SQLによる書込や正規の更新処理を迂回する実装では、これらのアプリケーション側の制約をDBだけで保証しない。標準ライブラリの保存モデルは変更しない。

### CHECK制約と入力検証

Monetail独自表のCHECKは保存データの整合性を保護するために用いる。既存のPK・FK・UNIQUE・NOT NULLを維持し、列挙値、真偽値の0/1、整数型・値域、数量正値、期間の前後関係、振替元と先の相違、周期設定の組み合わせ、残高・評価額の少なくとも一方の非NULL、支払メモの確認日・メモの少なくとも一方の非NULL、非課税区分の税率NULL等、確定した保存値の制約を維持する。各列のNULL許容条件に合わせてCHECKを定義する。

名前・メモ等の自由入力文字列の文字数・空文字・空白・改行の検証、UUID・日付・日時の書式や実在日等の入力形式検証はAPIおよび型付きアプリケーション処理（税率履歴取込CLI等）が担当し、同じ条件の補助CHECKは設けない。独自SQLite関数による入力検証も導入しない。入力形式のCHECKを省いてもAPIの値・検証・正規化契約は変更しない。Identity・OpenIddictの標準制約は維持する。直接SQLでの書込はアプリケーションの入力検証を迂回するため、正しい形式・実在日・正規化済み値を保証しない。

## 初期化

WAL・同期・チェックポイントの設定は[SQLite接続・耐障害性](../../42-api-foundation.md#sqlite接続耐障害性)に従う。

正式リリース前の新規DB作成・接続設定・既存DBの検証は[DB初期化・運用](../../42-api-foundation.md#db初期化登録復旧コマンド)を正本とし、EF Coreの標準スキーマ生成機能を優先する。旧Windows版のデータ引継ぎは[移行と後続](../../ledger-core-transition.md#新規利用と既存dbの境界)を参照する。既存DBの自動変換を行わない。

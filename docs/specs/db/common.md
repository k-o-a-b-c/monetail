# 共通DB仕様

新APIの認証・業務DBに共通する保存構成の正本。対象固有の型、表記、キー、制約、既定値は各DB正本を優先する。

## 保存構成

- [API構成](../../architecture-api.md#認証ライブラリとdb)に従い、アプリごとに独立した単一SQLite DBを用いる。認証から家計簿・人物への外部キーを設けない。業務側からの認証ID参照は各物理仕様に従う。
- 認証・OAuthの標準モデルは採用版のIdentity・OpenIddictを使用する。認証用の独自表と業務表は別に管理する。
- SQLiteのTEXT・INTEGER・BLOB等の物理型、NULL許容、比較、値域は各表の定義に従う。API通信のUUID・日時・金額の表現を、そのままDBの表記に変更することは要求しない。
- UTCの監査日時と、タイムゾーンなしの取引日時・暦日を区別して保存する。取引日時の秒精度・固定書式、暦日の固定桁ISO書式等は該当表に従う。認証IDや既存の認証モデルの列名を、業務表の命名へ機械的に置換しない。

## UUIDの保存

Monetail独自のUUID（認証ID、業務ID、参照ID、要求ID、更新版・順序版）はSQLiteのTEXTにハイフン付き36文字の標準D形式で保存する。C#ではGuidを基本とし、[Microsoft.Data.Sqliteの標準マッピング](https://learn.microsoft.com/ja-jp/dotnet/standard/data/sqlite/types)を優先する。NULL許容は各列の仕様に従う。UUIDの大文字・小文字は採用版の標準マッピングに揃え、同じキーのPK・FK・照合パラメーターで表記が混在しないようにする。Identity・OpenIddictの標準モデルと非UUIDの識別子・トークン等の固有形式は維持する。文字列型の認証IDを参照する場合も参照元・参照先で同じ保存表記を使用する。

UUID値と生成バージョン、DBの一意性・参照制約、IDによる順序・ページングの契約を維持する。APIの入出力は[共通UUID契約](../api/common/validation.md#uuid)に従い、出力の小文字D形式はDBの表記と区別する。

## ハッシュの保存

アプリ独自のセッション識別子・認証招待コード・家計簿招待トークン・認証／業務の成功再送記録に用いるSHA-256ハッシュは、32バイトの生のダイジェストを `BLOB NOT NULL`（C# `byte[]`）で保持する。16進数やBase64への文字列変換を保存のために行わない。照合はバイト列の値で行う。ハッシュの入力と正規化、秘密値の扱いは各契約に従う。Identity・OpenIddictの標準保存モデルやDBに保存しないカーソル、HTTP上の表現は変更対象としない。

## 整合性

- FK・削除動作・NULL・一意性・値域は各テーブルの確定制約に従う。家計簿内の業務参照は対象の複合FK等で所属を保証する。認証・業務の成功再送記録は分離する。
- SQLiteの型アフィニティ・文字列関数だけではAPIの精度・Unicode・文字数・形式を一律に保証できない。DBの物理制約と[APIの入力検証](../api/common/validation.md)の役割を区別する。
- 更新版・監査列・成功再送記録の保存範囲・変更時点は対象機能のDB仕様と[原子性](../api/common/concurrency.md)・[再送](../api/common/retries.md)に従う。認証固有の条件は[認証API](../api/README.md#auth-api)を適用する。
- 追加索引・実行計画の評価、DB実装規約は[DB設計Skill](../../../.agents/skills/monetail-db-design/SKILL.md)を参照する。

## 初期化

正式リリース前は[DB初期化・運用](../../42-api-foundation.md#db初期化登録復旧コマンド)に従う。旧Windows版のデータ引継ぎは[移行と後続](../../ledger-core-transition.md#新規利用と既存dbの境界)を参照する。既存DBの自動変換を行わない。

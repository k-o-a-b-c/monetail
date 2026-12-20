---
name: monetail-api-architecture
description: "monetail APIの機能別構成、Endpoint・Service/Handler・EF Coreの責務、認証ライブラリの境界、実装設計・構造レビュー用。外部契約はmonetail-api-designを参照する。"
---

# monetail APIの内部設計と責務分離

## 1. 適用範囲

APIの内部設計・実装・リファクタリング・構造レビュー・Codex向け指示に適用する。[AGENTS.md](../../../AGENTS.md)と[karpathy-guidelines](../karpathy-guidelines/SKILL.md)に従う。外部契約・標準規格・認証セキュリティの検証は[monetail-api-design](../monetail-api-design/SKILL.md)、プロジェクト・機能の目標構成は[API構成](../../../docs/architecture/api.md)、テスト方針は[tests/README.md](../../../tests/README.md#apiの構造変更と検証)を参照する。目標構成を実装済みとみなさない。

## 2. 基本構造

機能別アーキテクチャ（Vertical Slice Architectureを基礎とする）を基本とし、機能内でHTTP・業務処理・永続化の責務を分ける。

| 責務 | 担当 |
| --- | --- |
| Endpoint | Minimal APIのルーティング・バインド・認証ポリシー・HTTP応答への変換。標準のRoute Group・Middleware・Endpoint Filterを優先する |
| Service / Handler | 業務ルール、対象単位の認可、入力内容の検証、再送・版照合、トランザクションと操作の調停 |
| DbContext / Entity | EF Coreによる取得・変更追跡・永続化・DB制約。業務サービスから直接利用できる |
| Program.cs | 起動・DI・ルート登録・管理コマンドの組み立て。業務処理を持たせない |

- 単純な機能は機能単位のServiceにまとめ、複雑な機能は操作単位のHandlerや必要な補助クラスへ分ける。読取・書込の分離（CQRS）は必要な範囲に限る。一操作一クラス・一DTO一ファイルなどの形式を強制しない。
- ASP.NET Core標準のDIを使う。Repository、独自Unit of Work、汎用CRUD基底クラス、MediatR等の仲介ライブラリを原則導入しない。Interface・抽象クラスは具体的な必要性がある場合だけ設ける。
- HTTP固有の入力形式・応答の変換は境界で扱う。業務処理にHttpContextやIResult、HTTPヘッダーを伝搬させない。認証プロトコル固有の処理もHTTP境界と認証内部の責務を区別する。
- 他機能の保存モデルへの参照・DbContextからの直接取得は許可し、他機能のServiceは必要な場合だけ利用する。他機能のEndpointを呼び出さず、循環依存を作らない。共通の業務ルールは重複させない。

## 3. 共通処理とモデル

- 共通処理は原則DIによる合成で利用する。認証・セッションは独立認証ライブラリ、家計簿の参加・権限は業務側、エラーのHTTP変換はHTTP境界、業務再送は業務共通サービスで扱う。認証固有の再送と業務再送を統合しない。
- 共通入力・エラー処理には標準機能を優先する。標準バインド・検証によって、認証・基本認可・JSON検証・個別認可等の確定済み優先順位やエラー形式が変わらないことを確認する。必要な手動処理は契約を維持できる最小限に限る。
- Request/Response DTOは原則型付きとし、Entityと分離する。明示的なC#変換とLINQによる読取DTOへの投影を優先する。DTOとEntityを継承関係にせず、AutoMapper等を導入しない。objectやJsonElementは契約上必要な箇所に限定し、置換時にnull・省略・不正入力・検証順序を保持する。
- カーソル保護はASP.NET Core Data Protection、共通金額計算は既存の`Monetail.Domain`を優先する。個別の具体的契約と配置は各正本に従う。

## 4. DBとトランザクション

- HTTP要求単位のScoped DbContextを基本とし、非同期DB操作とCancellationTokenの伝達を原則とする。読取専用クエリは原則AsNoTrackingを使用する。
- 操作を担当するService/Handlerが確定範囲を管理する。共通実行処理を用いる場合も、業務書込に必要な参加・権限・対象所属・参照整合性・再送照合／記録・版照合を[更新版・原子性](../../../docs/specs/api/common/concurrency.md)に従い同一書込トランザクションで確定まで保証する。EF Core標準のSaveChanges・トランザクションを優先し、必要な場合のみ明示的に開始する。呼出先が独自に確定して原子性を損なわない。
- 業務APIの受付時認証・認可の確認時点は[共通HTTP境界・認可](../../../docs/specs/api/common/http.md#共通http境界認可)に従う。処理中の認証再検証・同じ認可条件の重複照会は設けず、認証・全体アカウント管理の固有の確定前照合は[認証共通契約](../../../docs/specs/api/auth/security.md#検証順序とエラー応答)に従う。応答圧縮の形式選択を業務書込の確定条件にしない。
- 楽観的排他はEF CoreのConcurrency Tokenを優先する。SQLiteでは[共通DB仕様](../../../docs/specs/db/common.md#更新版順序版の生成と照合)に従って操作単位で更新版・順序版を明示的に生成する。要求版・最新情報・無変更時・競合判定などの外部契約を維持する。照合対象は操作に必要な版に限定し、行更新版と順序版の独立性を維持する。具体的なConcurrency Tokenの適用・条件更新は同共通DB仕様に従う。
- 認証用DbContext基底を業務DbContextが継承し、同じScoped実体を認証サービス・Identity・OpenIddict・業務処理に供給する。基底と派生を別々に生成しない。DI登録、モデル構築、DB初期化・検証・トランザクション共有は採用版で実証してから確定する。具体的な構成は[API構成](../../../docs/architecture/api.md#認証ライブラリとdb)を参照する。

## 5. 設計・レビュー

実装前の調査・設計提示・承認・変更範囲は[AGENTS.md](../../../AGENTS.md)に従う。巨大クラスをpartialで分けただけでは責務分離とみなさない。

- 機能間の循環依存、認証から業務への依存、HTTP/業務/DBの責務混在、共通ルールの重複、不必要な汎用化・中間層を確認する。
- 外部契約のレビューは[API設計Skillのチェックリスト](../monetail-api-design/SKILL.md#4-レビューチェックリスト)に従う。内部構造の変更でも優先順位・異常系・原子性を維持し、実装の未対応契約を確定契約と混同しない。認証・DB・DIへの影響がある場合は実行時・テスト時双方で同一Scoped実体を確認する。
- 検証方法は[テスト台帳](../../../tests/README.md#apiの構造変更と検証)に従う。構造検査が未導入なら成功扱いしない。具体的な未対応契約はAPI実装台帳、構造上の未移行は構成正本と区別する。

## 6. 標準実装の参照

[公式資料の参照方針](../monetail-api-design/SKILL.md#2-外部資料の採用方針)に従い、採用版の動作・パッケージ・DI構成を対象範囲で確認する。以下は内部設計の参考であり、外部契約の変更根拠にはしない。

- [ASP.NET Core Minimal API — Route handlers / Route groups](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/route-handlers)
- [EF Core — DbContextの寿命・構成・継承](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/)
- [EF Core — トランザクション](https://learn.microsoft.com/en-us/ef/core/saving/transactions)
- [EF Core — 楽観的排他制御・アプリケーション管理トークン](https://learn.microsoft.com/en-us/ef/core/saving/concurrency)
- [ASP.NET Core — 統合テスト](https://learn.microsoft.com/en-us/aspnet/core/test/integration-tests)

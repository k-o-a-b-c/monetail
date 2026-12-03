# 旧Windows版アーキテクチャ・処理フロー

[← 全体構成の入口](README.md)

## 構成

```text
Windows デスクトップアプリ
  ViewForm / Register*Form / DetailViewForm（Windows Forms UI）
       ├── Receipt・Balance・Transfer・Master（VB.NETデータクラス）
       │      └── Receiptの計算プロパティ + Calculation（税・割引・残高）
       └── DataAccess + DataAccessList（System.Data.SQLite、SQL直書き）
                  └── ローカル SQLite ファイル
```

- 言語: **VB.NET**、UI: **Windows Forms**、ターゲット: **.NET Framework 4.8**
- ソリューション: `HouseholdAccountsBeta/HouseholdAccountsBeta.sln`
- プロジェクト: `HouseholdAccountsBeta` と `OriginalControls`
- DBライブラリ: `System.Data.SQLite.Core 1.0.113.1`（`packages.config`）、参照は `System.Data.SQLite 1.0.113.0` として記載。
- チャート: `System.Windows.Forms.DataVisualization.Charting`
- 起動フォーム: `ViewForm`（`My Project/Application.Designer.vb`）
- 現行データ操作: WindowsクライアントからSQLiteへ直接SQL発行。APIへの接続切替やクラウド同期は行っていない。



## ディレクトリ

| パス | 責務 |
| --- | --- |
| `HouseholdAccountsBeta/HouseholdAccountsBeta/Control/` | 画面、イベント、操作、集計表示 |
| `.../Data/Data/` | レシート・振替・残高などの取引オブジェクト |
| `.../Data/Master/` | 人・分類・支払方法・店舗・税率・ポイントマスタ |
| `.../Data/Statistics/` | 集計用DTO |
| `.../DataAccess/` | SQLite接続、SELECT/INSERT/UPDATE/DELETE、履歴取得 |
| `.../Logic/Calculation.vb` | 税・分類／明細参考額・残高の計算 |
| `.../Logic/IntegerExpression.vb` | 単価・値引額の整数式評価。乗算優先・入力不正や桁あふれは0 |
| `.../Logic/ReceiptAmountValidation.vb` | 既存計算を使う金額範囲の確認。反映候補と選択税設定で確認し、元モデルを変更しない |
| `.../MasterConfig/` | マスタ編集用と思われるXMLメタデータ（画面CRUDは未実装） |
| `HouseholdAccountsBeta/OriginalControls/` | 独自テキストボックスなどのコントロール |

## 起動と処理の境界

- `ViewForm_Load`は`DatabaseStartup.TryOpenConfiguredDatabase`を通じて設定・ファイル・必要な構造を確認する。XMLの設定方法と失敗時の案内は[DB接続設定](database-startup-settings.md)を参照する。
- フォームは画面入力とマスタ選択を扱い、一覧・編集では`DataAccess`の取引モデルを利用する。マスタの一部は初回SELECT後にDataAccess内で保持する。保存と読込の単位は[データフロー](data-flow.md)、金額と集計は[計算契約](calculation-contract.md)を参照する。
- 一部の既存処理では`Environment.UserName`でWindowsログイン名を識別する。アプリ独自のログイン認証、家計簿ごとの権限、スマートフォン入力・クラウド同期は提供していない。
- `MasterMaintenanceForm`は空の雛形で、対応するメイン画面の「設定」は非表示。ポイントはマスタ・モデル・DDLが存在するが、レシートへの登録・再読込は未実装。[旧DB定義](database.md)。

## 開発・検証

Windowsと.NET Framework 4.8用のVisual Studio開発機能が必要。ソリューションを開き、NuGetパッケージを復元してビルドする。起動に使う旧版DBには[元DDLと旧版用の更新SQL](README.md#旧windows版の資料)に加えマスタ初期データが必要。実データをGitHubに置かない。ビルド・一時DBによる自動テストは[テスト台帳](../../tests/README.md)、Windowsの手動操作は[手動確認](../../tests/legacy-manual-checks.md)を参照する。

[ソリューション](../../HouseholdAccountsBeta/HouseholdAccountsBeta.sln)・[VBプロジェクト](../../HouseholdAccountsBeta/HouseholdAccountsBeta/HouseholdAccountsBeta.vbproj)・[設定](../../HouseholdAccountsBeta/HouseholdAccountsBeta/App.config)・[依存パッケージ](../../HouseholdAccountsBeta/HouseholdAccountsBeta/packages.config)

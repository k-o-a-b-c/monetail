# リポジトリ内の配置・CI・関連資料

[← 全体構成の入口](../INDEX.md#新版のアーキテクチャ)

## ディレクトリ

| パス | 責務 |
| --- | --- |
| `HouseholdAccountsBeta/` | [旧VB.NET／WinForms版のディレクトリ構成](../legacy/architecture.md#ディレクトリ) |
| `src/Monetail.Api/` | ASP.NET Core API。現行契約は[認証API](../specs/api/README.md#auth-api)、家計簿設計は[文書の入口](../INDEX.md#新版の仕様) |
| `src/Monetail.Domain/` | API/Windows Clientが共有する.NET 11の業務ルール。業務enum、レシート計算・入力検証・結果モデルなどを保持する。BCLだけに依存する |
| `src/Monetail.WinUI/` | Windows 11向けアプリ。ホーム・左ナビゲーションと右側の人物一覧。ClientConnectionで既存Clientを構成し、MainWindowの接続・認証・家計簿操作を分担する |
| `tests/Monetail.WinUI.Smoke/` | 製品の起動と、同じXAML・コードを使った合成データの画面スモーク。単発画像の取得も担当 |
| `src/Monetail.Windows.Client/` | UIから独立した業務API通信・家計簿操作・業務マスタキャッシュ・業務入力。認証は独立ライブラリを参照する |
| `src/Monetail.Windows.Authentication/` | [Windows認証ライブラリ](windows-authentication.md#ライブラリとホスト)。OAuth・接続設定・DPAPI保存・排他・セッション。専用保存先とアプリ識別子はホストが指定する |
| `tests/Monetail.Windows.Client.Tests/` / `tests/Monetail.Windows.Storage.Tests/` | クライアントの合成HTTP・ループバック・保存テストと、Windows上の実DPAPI検証 |
| `src/Monetail.Authentication/` | 認証・全体アカウント管理の.NET 11ライブラリ。認証用DbContext基底、Identity・OpenIddict、認証ルートとWebリソース。ホストが接続・構成・全体DB初期化を担当する |
| `tests/Monetail.Api.Tests/` | APIのHTTP統合テストとDocker起動確認 |
| `Dockerfile` / `compose.yaml` | APIだけのビルド・非root起動とループバックへのポート公開 |
| `tests/` | 実製品ソースを使う計算・Windows永続化／画面テスト、SQLite移行テスト |
| `.github/workflows/tests.yml` | Linux／Windowsのテストと既存ソリューションのWindowsビルド |
| `.github/scripts/` | Git差分・テストの依存先からCI実行対象を選ぶ処理と回帰テスト |

## NuGetパッケージ管理

新版の `Monetail.*` プロジェクトが直接参照するNuGetパッケージのバージョンは、ルートの [Directory.Packages.props](../../Directory.Packages.props) で管理する。参照するパッケージと参照条件は、各プロジェクトまたは共有の `WinUI.props` に記載する。

## 自動検証

[Testsワークフロー](../../.github/workflows/tests.yml)は変更ファイルとテストの参照先に応じて、Linuxの計算・移行、Windowsの実SQLite／画面・既存ビルド、レシート読込性能、API・Dockerの検証を選んで実行する。Markdownだけの変更では重い検証を省略し、未分類の変更は選択処理で停止する。選択規則・自動テストの構成・CI結果の参照先は[tests/README.md](../../tests/README.md)を参照する。

旧Windows版の検証対象の詳細は[旧Windowsの構成](../../tests/README.md)を参照する。


## 関連する詳細資料

- [操作ガイド](../legacy/user-guide.md) — 画面の入出力・利用者の操作
- [DBリレーション・データフロー](../legacy/data-flow.md) — ER図、SQL読込・保存・更新・削除
- [DB検査・バックアップ](../legacy/db-audit.md) — 調査用SQLと安全な確認手順
- [APIの土台](../deployment/api-operations.md) — API単独の起動・Docker・CIと未実装の境界

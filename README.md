# monetail-legacy

明細・分類・対象者を細かく記録するWindows向け家計簿と、Web化に向けたAPIのリポジトリです。

- 旧Windows版: VB.NET / WinForms / .NET Framework 4.8 / SQLite
- 新Windows版: Windows 11 / C# / .NET 11 / WinUI 3。構成と実装範囲は[構成](docs/architecture/winui.md#新版windows版の構成)を参照
- API: C# / ASP.NET Core / .NET 11。実装範囲は[認証契約](docs/specs/api/README.md#auth-api)と[家計簿設計](docs/INDEX.md#新版の仕様)を参照

## まず読むもの

製品の全体像は[monetailの概要](docs/specs/business/product-overview.md)を参照してください。詳細な仕様は[文書の入口・更新先](docs/INDEX.md)から対応する正本を選びます。

| 用途 | 文書 |
| --- | --- |
| 次に進めること | [ロードマップ](docs/INDEX.md#ロードマップ) |
| APIの認証仕様 | [認証・アカウント管理](docs/specs/api/README.md#auth-api) |
| 新規利用・家計簿の設計 | [家計簿設計](docs/INDEX.md#新版の仕様) |
| 認証を別アプリに組み込む | [ブラウザー専用の最小サンプル](samples/Authentication.Browser/README.md) |
| APIを起動・運用する | [起動・設定・管理コマンド](docs/deployment/api-operations.md)・[配備共通要件](docs/deployment/README.md) |
| Docker対応サーバーでAPIを動かす（構成例） | [DockerとHTTPS転送のセットアップ例](docs/deployment/docker-tailscale.md) |
| 検証する | [テスト](tests/README.md) |
| Windows版を操作する | [操作ガイド](docs/legacy/user-guide.md) |

## 開発・起動

旧Windows版は[ソリューション](HouseholdAccountsBeta/HouseholdAccountsBeta.sln)をVisual Studioで開き、NuGet復元後にビルドします。DBは含みません。[接続設定](docs/legacy/database-startup-settings.md)に従ってバックアップしたコピーを指定し、新規セットアップにはマスタの準備も必要です。

APIは.NET 11、Docker Composeで起動できます。起動前に必要な認証設定・永続化領域の準備と、稼働確認・復旧の操作は[運用手順](docs/deployment/api-operations.md)を参照してください。

実データ・秘密・.envをコミットしないでください。自動テストの成功と、実端末・実DB・本番配備の確認は区別します。

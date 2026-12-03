# 文書の入口と更新先

変更対象の正本を選び、他の文書からは正本へ直接リンクする。API・DB・WinUIの実装状況、未対応差分、検証結果は各台帳で管理する。

## 新版の仕様

| 内容 | 正本・更新先 |
| --- | --- |
| 製品概要 | [目的・基本概念・機能](specs/business/product-overview.md) |
| 業務規則・計算・権限 | [業務仕様](specs/business/README.md) |
| 認証・アカウント管理、業務API、実装台帳 | [API仕様](specs/api/README.md) |
| DB共通・機能別仕様、実装台帳 | [DB仕様](specs/db/README.md) |
| WinUIの機能別仕様・画面台帳 | [WinUI仕様](specs/winui/README.md)・[画面台帳・未決定事項](specs/winui/screen-inventory.md) |
| WinUI共通のレイアウト・高DPI・入力操作 | [UI設計](../UI_DESIGN.md)・[ホームと共通フィルター](../UI_DESIGN.md#ホーム)・[入力コントロール](specs/winui/common/input.md) |
| Webでの登録・ログイン・パスキー・アカウント管理 | [Webの認証画面](specs/web/onboarding.md#ブラウザーでの登録モード) |
| Webでの家計簿への参加・招待エラー | [Webの参加確認](specs/web/ledger-invitations.md#家計簿の参加確認結果) |

## 新版のアーキテクチャ

- [APIの責務・依存・目標構成](architecture/api.md)
- [WinUI 3とWindows Clientの構成](architecture/winui.md)・[Windows Clientの認証・保存・復元](architecture/windows-authentication.md)
- [リポジトリ配置とCI](architecture/repository.md)

## 配備と運用

- [配備共通要件](deployment/README.md)・[DockerとTailscale Serveの構成例](deployment/docker-tailscale.md)
- [API起動・DB初期化・管理CLI・復旧](deployment/api-operations.md)

## 旧Windows版とデータ引継ぎ

旧Windows版の資料はVB.NET／WinForms版の動作・DB・検証記録を調べるために使う。新版の仕様は上記の各正本を参照する。

- [旧版資料の入口](legacy/README.md)
- [新旧比較の入口](migration/feature-comparison.md)・[旧DBから新版への引継ぎ](migration/legacy-database.md)

引継ぎに必要な差分は上記で確認できる。過去の比較・監査の原文と当時の実装状況は[固定リンク](history/README.md#新旧比較と新版の検証)を参照する。

## 検証と判断履歴

- [テスト・CIの正本](../tests/README.md)
- [決定記録](history/decisions.md)・[設計・検証の履歴](history/README.md)

DEC番号は必要な判断を探す識別子として使う。過去の判断を参照する際は判断時点の条件を確認する。

## ロードマップ

### 進め方

Windows版の操作とデータ保全を尊重し、Webでの業務入力より先にWindows版をAPIへ接続する。Web化は必須とし、Web入力はレシート、次に振替を優先する（DEC-024）。

### 現在地と次の作業

- 認証は招待制を既定とし、設定で有効にする自己登録もAPIとWeb画面に対応済み。認証ライブラリの独立化は工程1-Aで実装した。認証契約への未対応差分は[認証の実装台帳](specs/api/implementation/auth.md)、構成の後続工程は[API構成](architecture/api.md#apiの責務と依存)を参照する。
- WinUIは接続・ログイン・家計簿選択／作成／切替と、人物・科目・支払方法・参加者・招待の管理画面を実装している。記録ホームではレシートと振替の一覧が接続済みで、振替は入力・保存・削除にも対応する。レシートの画面からの全体保存、残高一覧・入力、支払メモ、集計・分析は後続。確定契約への差分と進捗は[画面台帳](specs/winui/screen-inventory.md)・[API実装台帳](specs/api/README.md#3-機能別の実装状況契約参照先)・[DB実装台帳](specs/db/README.md)を参照する。
- Webは登録・ログイン・アカウント管理と家計簿招待の受領・参加確認を提供する。通常の家計簿作成・記録ホームや業務入力のWeb画面への接続は後続。

### 残る確認・保留

- 実Windowsでの操作、実レシート・実DBとの照合、実配備の切替・ロールバックとバックアップ復旧の確認。自動検証の範囲は[テスト・CI](../tests/README.md)を参照する。
- 旧Windows版DBからの一度きりの[データ引継ぎ](migration/legacy-database.md)と、そのリハーサル。
- ポイントの採用範囲と、WebのPC／スマートフォンでの業務画面。

完了済みの作業や過去の候補は[履歴](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/history.md#note-07)へ保存した。履歴に残る未実施確認を完了済みとみなさない。検証結果は[tests/README.md](../tests/README.md)だけを更新する。

# 文書の入口と更新先

変更対象の正本を選び、他の文書からは正本へ直接リンクする。API・DB・WinUIの実装状況、未対応差分、検証結果は各台帳で管理する。

## 新版の仕様

| 内容 | 正本・更新先 |
| --- | --- |
| 製品概要 | [目的・基本概念・機能](specs/business/product-overview.md) |
| 業務規則・計算・権限 | [業務仕様](specs/business/README.md) |
| 認証・アカウント管理、業務API、実装台帳 | [API仕様](specs/api/README.md) |
| DB共通・機能別仕様、実装台帳 | [DB仕様](specs/db/README.md) |
| WinUIの機能別仕様・画面台帳 | [WinUI仕様](specs/winui/README.md)・[画面台帳](specs/winui/screen-inventory.md) |
| WinUI共通のレイアウト・高DPI・入力操作 | [UI設計](../UI_DESIGN.md)・[入力コントロール](specs/winui/common/input.md) |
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

比較資料は照合時点の記録。現在の仕様・実装状況・未決定事項は新版の正本と各実装台帳を参照する。

## 検証と判断履歴

- [テスト・CIの正本](../tests/README.md)
- [決定記録](history/decisions.md)・[設計・検証の履歴](history/README.md)

DEC番号は必要な判断を探す識別子として使う。過去の判断を参照する際は判断時点の条件を確認する。

## ロードマップ

進め方・優先順位の正本。各機能の仕様・実装状況は[文書案内](INDEX.md)の正本を参照し、この文書に複製しない。

### 進め方

Windows版の操作とデータ保全を尊重し、Webでの業務入力より先にWindows版をAPIへ接続する。Web化は必須とし、Web入力はレシート、次に振替を優先する。未確定の仕様は確認してから実装する。

### 次の順序

1. 招待制を当面維持しつつ一般公開の自己登録へ設定で移行できる設計を先に整理し、認証API・登録画面・濫用対策・復旧の未決定条件を確認後に段階的に実装する（[DEC-110](specs/api/auth/registration.md#登録モード)）。
2. Windows版の接続・認証・家計簿選択・作成・切替の画面を実機で確認し、必要な調整を行う。
3. 家計簿内の人物・任意対応・マスタと業務データのAPIを実装し、Windows版の参照・レシート入力から順に接続する。振替・残高・集計等も段階的に移す。
4. 同じAPIへWebの業務画面を接続する。登録・ログイン・招待・家計簿切替の実装済み範囲と未実装範囲を区別する。

未対応差分・未決定事項は[API実装台帳](specs/api/README.md)・[DB仕様と実装台帳](specs/db/README.md)・[画面台帳](specs/winui/screen-inventory.md)を参照する。通常の起動・運用は[API起動・運用](deployment/api-operations.md)、認証は[認証API](specs/api/README.md#auth-api)。

### 残る確認・保留

- Windowsの手動操作、実レシートとの照合、実DBの型・FK・索引・日付境界・参考配分とバックアップ復旧の確認。自動テスト成功と区別する。
- 共有フォルダー・複数プロセス・WAL等の残る競合条件、未網羅の入力・表示・移行の例外、切替・ロールバックとバージョンタグの整備。
- 支払方法の有効期限、ポイントの採用範囲、PC／スマートフォンでの業務画面。Windows追加要望は[旧版の改修要件](legacy/requested-enhancements.md)。
- 新構成確定後の一度きりの既存DB引継ぎと、必要最小限のスクリプト・合成データでのリハーサル。常設の移行画面・APIは作らない。

完了済みの作業や過去の候補は[履歴](https://github.com/k-o-a-b-c/monetail/blob/c820ac4fd13c2f76318b88108e8fe68c4f300ef6/docs/history.md#note-07)へ保存した。履歴に残る未実施確認を完了済みとみなさない。検証結果は[tests/README.md](../tests/README.md)だけを更新する。

# Webの画面仕様

認証・アカウント管理・家計簿招待のほか、家計簿選択、レシートと振替の月一覧・閲覧・新規登録・編集・削除を扱う。Windowsの操作は[WinUI仕様](../winui/README.md)を参照する。PC・スマートフォンとも通常のページ遷移を使用し、入力・計算・登録の状態だけをページ内で更新する。

## 記載範囲と記述形式

| 内容 | 正本 |
| --- | --- |
| 表示・入力・操作・画面遷移・エラーと復帰 | 本ページが案内する共通・機能別仕様 |
| 業務規則・計算・権限 | [業務仕様](../business/README.md) |
| HTTP・JSON・認証・認可・再送契約 | [API仕様](../api/README.md) |
| スキーマ・物理制約・保存形式 | [DB仕様](../db/README.md) |
| 認証ライブラリ・ホストの責務と依存 | [API構成](../../architecture/api.md) |
| Web標準・設計とレビュー・検証方法 | [Web設計Skill](../../../.agents/skills/monetail-web-design/SKILL.md)・[テスト・CI](../../../tests/README.md) |
| 実装状況・未対応差分・未決定事項 | [画面台帳](screen-inventory.md) |

機能別仕様は原則「対象・関連仕様」「画面構成」「初期状態」「操作」「画面遷移」「エラー・復旧」の順で記載する。複数画面は操作フロー単位にまとめてもよい。共通契約と他層の正本を直接参照し、確定契約のみを記載する。判断識別子は維持し、[決定記録](../../history/decisions.md)を参照する。

## 対応ブラウザー（DEC-532）

PC・スマートフォンの各OSの標準ブラウザーを開発・検証の対象とする。主な対象はWindowsのEdge、macOS・iOS/iPadOSのSafari、AndroidのChromeで、それぞれ最新安定版を基準とする。Firefoxは対応対象としない。対象外ブラウザーの利用自体を制限しない。

Baseline Widely availableの標準機能とブラウザーの既定動作を優先する。旧版・対象外ブラウザーのための互換処理は原則追加せず、対象環境で必要な機能が使えない場合は、複雑な互換実装よりも対象環境で共通して使える単純な標準機能による設計を優先する。

## 共通仕様

- [レイアウト](common/layout.md)：レスポンシブ配置・テーマ・文字サイズ・拡大率・アクセシビリティ・ダイアログ・日時表示・ページ離脱と復帰。
- [入力](common/input.md)：標準フォーム・検証・送信・パスキー操作。
- [エラー・認証復帰](common/errors.md)：入力・通信・認証エラー、認証状態の確認、結果不明、管理一覧の取得失敗、Cookie専用APIの403復帰、招待リンクエラー。

## 機能別仕様

- [家計簿選択・レシート一覧と入力](features/receipt-entry.md)
- [振替の月一覧・入力](features/transfers.md)

- [招待登録・自己登録・緊急復旧](features/registration.md)
- [ログイン・アカウント設定・ログアウト](features/login.md)
- [パスキー管理・本人再確認](features/passkeys.md)
- [全体アカウント管理](features/admin-accounts.md)
- [家計簿招待の受領・参加確認](features/ledger-invitations.md)

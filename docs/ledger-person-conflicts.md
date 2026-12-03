# 人物管理の競合・権限喪失と後続確認（旧文書の参照案内）

<a id="人物管理の競合権限喪失と後続確認"></a>

[文書INDEX](INDEX.md)

## 同時編集・失敗・再送（画面・後続業務）

人物固有の競合・並び順・通信失敗は[人物管理](ledger-persons.md)、参加者の競合は[参加者管理](ledger-participants.md)、APIの再送は[共通再送管理](specs/api/common/retries.md)を参照する。認証・全体アカウント管理の再送契約とは分離する。

## 管理画面・後続業務で確認する残りの項目

[画面台帳](screen-inventory.md)・[API実装台帳](specs/api/README.md)・[新規利用・登録と家計簿画面](ledger-onboarding.md)・[招待管理](ledger-invitations.md)を参照する。

<a id="一覧の並び方apiwinui-3実装済み"></a>

## 一覧の並び方

[参加者管理](ledger-participants.md)・[参加者API](specs/api/features/members.md)を参照する。

## 権限喪失・削除済み結果への再送

[管理画面の共通エラー処理](specs/winui/common/management-errors.md#権限喪失削除済み結果への再送)を参照する。

## 編集・削除対象不在時の処理

[管理画面の共通エラー処理](specs/winui/common/management-errors.md#編集削除対象不在時の処理)を参照する。

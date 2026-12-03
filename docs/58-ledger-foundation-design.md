# 58 家計簿のDB・APIと後続設計

このファイルは家計簿仕様の**入口と旧リンクの互換案内**です。仕様本文は担当領域ごとの正本に分割しています。Codexはタスクに関係する文書だけを読み、全ファイルを一括読込しないでください。

## 分野別の正本

| 内容 | 参照先 |
| --- | --- |
| 現行の仕様・実装台帳の入口 | [文書INDEX](INDEX.md) |
| 人物の仕様・一覧・追加／編集・削除・並び順 | [ledger-persons.md](./ledger-persons.md) |
| 参加者・権限・アカウントと人物の対応 | [ledger-participants.md](./ledger-participants.md) |
| 人物管理API・DB・作成要求の再送・整合性 | [人物API](specs/api/features/persons.md)・[人物DB](specs/db/features/persons.md)・[共通再送](specs/api/common/retries.md) |
| 新規利用・登録／ログイン画面・家計簿ホーム | [ledger-onboarding.md](./ledger-onboarding.md) |
| 家計簿の招待・参加受諾API | [招待API](specs/api/features/invitations.md) |
| 家計簿の招待・参加確認・招待エラー画面 | [ledger-invitations.md](./ledger-invitations.md) |
| Windows版の接続・ログイン・起動時の遷移 | [ledger-windows.md](./ledger-windows.md) |

実装状況は[API実装台帳](specs/api/README.md)・[DB実装台帳](specs/db/README.md)・[画面台帳](screen-inventory.md)を参照します。仕様を変更するときは担当する正本1か所を更新し、履歴や他分野へ同じ契約を複製しません。

## 過去の見出しリンク

既存の文書・決定履歴からの `58-ledger-foundation-design.md#...` を維持するための案内です。新しい参照は上表の正本へ直接リンクしてください。

<a id="58-家計簿のdbapiと後続設計"></a> [58 家計簿のDB・APIと後続設計](INDEX.md)

<a id="確定済みの前提"></a> [確定済みの前提](product-overview.md#基本となる概念)

<a id="確定した仕様dec-046048"></a> [確定した仕様（DEC-046・048）](specs/api/features/ledgers.md)

<a id="人物の管理dec-055apiとwindows画面実装"></a> [人物の管理（DEC-055・APIとWindows画面実装）](./ledger-persons.md#人物の管理dec-055apiとwindows画面実装)

<a id="人物管理画面同じウィンドウ内で切替"></a> [人物管理画面（同じウィンドウ内で切替）](./ledger-persons.md#人物管理画面同じウィンドウ内で切替)

<a id="人物とアカウントの対応付けapi実装画面未実装"></a> [人物とアカウントの対応付け](./ledger-participants.md#人物とアカウントの対応付けapi実装画面未実装)

<a id="人物管理apidb実装済み"></a> [人物管理API](specs/api/features/persons.md)

<a id="新版の業務モデルdb設計方針未実装"></a> [新版の業務モデル・DB設計方針](specs/db/README.md#業務モデルの設計方針)

<a id="保存構成apiの初回定義へ実装済み"></a> [保存構成](specs/db/README.md#業務db)

<a id="家計簿作成と再送"></a> [家計簿作成と再送](specs/api/features/ledgers.md#7-整合性作成の再送)

<a id="作成参照apiと後続案"></a> [作成・参照APIと後続案](specs/api/features/ledgers.md#2-エンドポイントと権限)

<a id="アカウント単位の回数制限dec-049"></a> [アカウント単位の回数制限（DEC-049）](specs/api/common/http.md#アカウント単位の回数制限)

<a id="新規利用の方針dec-037046"></a> [新規利用の方針（DEC-037〜046）](./ledger-onboarding.md#新規利用の方針dec-037046)

<a id="登録ログインの3画面dec-050未実装"></a> [登録・ログインの3画面](./ledger-onboarding.md#登録ログインの3画面dec-050未実装)

<a id="所属0件の家計簿作成画面"></a> [所属0件の家計簿作成画面](./ledger-onboarding.md#所属0件の家計簿作成画面)

<a id="所属1件以上で開く家計簿"></a> [所属1件以上で開く家計簿](./ledger-onboarding.md#所属1件以上で開く家計簿)

<a id="家計簿のホーム切替追加"></a> [家計簿のホーム・切替・追加](./ledger-onboarding.md#家計簿のホーム切替追加)

<a id="家計簿への招待の発行一覧取消api実装画面未実装"></a> [家計簿への招待の発行・一覧・取消](./ledger-invitations.md#家計簿への招待の発行一覧取消api実装画面未実装)

<a id="家計簿の参加確認結果未実装"></a> [家計簿の参加確認・結果](./ledger-invitations.md#家計簿の参加確認結果未実装)

<a id="招待リンクの共通エラー画面未実装"></a> [招待リンクの共通エラー画面](./ledger-invitations.md#招待リンクの共通エラー画面未実装)

<a id="アカウント操作の入口未実装"></a> [アカウント操作の入口（未実装）](./ledger-onboarding.md#アカウント操作の入口未実装)

<a id="新規利用と既存dbの境界"></a> [新規利用と既存DBの境界](./ledger-core-transition.md#新規利用と既存dbの境界)

<a id="windows版のapi対応を先行する実装中"></a> [Windows版のAPI対応](./ledger-windows.md#windows版のapi対応を先行する実装中)

<a id="windows版の接続先設定"></a> [Windows版の接続先設定](./ledger-windows.md#windows版の接続先設定)

<a id="windows版の起動表示接続失敗時の操作"></a> [Windows版の起動表示・接続失敗時の操作](./ledger-windows.md#windows版の起動表示接続失敗時の操作)

<a id="windows版のログイン認証待ちブラウザー完了表示"></a> [Windows版のログイン・認証待ち・ブラウザー完了表示](./ledger-windows.md#windows版のログイン認証待ちブラウザー完了表示)

<a id="次の実装と確認"></a> [次の実装と確認](specs/api/README.md#3-機能別の実装状況契約参照先)

<a id="後続で確定すること"></a> [後続で確定すること](specs/api/README.md#共通契約の文書整理で維持する未確定事項)

<a id="人物の管理dec-055未実装"></a> [人物の管理（DEC-055・APIとWindows画面実装）](./ledger-persons.md#人物の管理dec-055未実装)

<a id="人物とアカウントの対応付け一部確認済み未実装"></a> [人物とアカウントの対応付け](./ledger-participants.md#人物とアカウントの対応付け一部確認済み未実装)

<a id="人物管理apidbの具体案一部確認済み未実装"></a> [人物管理API](specs/api/features/persons.md)

<a id="家計簿への招待の発行一覧取消未実装"></a> [家計簿への招待の発行・一覧・取消](./ledger-invitations.md#家計簿への招待の発行一覧取消未実装)


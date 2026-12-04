# 新旧Windows版の操作差分

新版の開発・受入確認で、旧版の操作を照合するための索引。現在の仕様は各機能の正本、実装状況は[画面台帳](../specs/winui/screen-inventory.md)を参照する。旧値を新DBへ移すときは[引継ぎ手順](legacy-database.md)と[データ・計算差分](data-calculation-audit.md)を先に確認する。

| 領域 | 旧Windows版の比較基準 | 新版で照合する内容 |
| --- | --- | --- |
| 起動・人物・マスタ | XMLでSQLiteを指定し、Windowsログイン名を一部の識別に使う。`MasterMaintenanceForm`は雛形 | API接続、アカウント・家計簿ごとの参加者と人物、支払方法所有者を分ける。旧人物コードとアカウントの対応は移行時に明示する。[接続](../specs/winui/features/connection.md)・[人物](../specs/winui/features/persons.md)・[参加者](../specs/winui/features/members.md) |
| ホーム・一覧 | 同じ月のレシート・振替・残高を表示。残高一覧には人物・支払方法での絞り込みを適用しない。登録／更新後に対象行を選ぶ | 3一覧と共通フィルター、適用範囲、読込・保存後の選択と表示位置を新版で確認する。[UI設計](../specs/winui/features/record-home.md#画面構成)・[画面台帳](../specs/winui/screen-inventory.md) |
| レシートの入力 | 分類グループに税率、明細に課税対象を持つ。グループ統合、明細操作、未設定対象者の表示、税端数プレビューと即時流用がある | 科目内の複数実税率、明細下書きの保護、正式計算と参考額、確認後の保存を照合する。[レシート画面](../specs/winui/features/receipts.md)・[旧入力](../legacy/input.md) |
| 店舗・履歴 | 店舗マスタとレシート履歴で店名・所在地・支払方法・分類等を補う。旧版の端数方式の初期値は同店・同Windows利用者の直近レシート | 保存値と手動入力を守る条件、候補と自動補完を切り分ける。旧マスタの優先順位をそのまま流用しない。[レシート履歴](../specs/winui/features/receipt-history.md) |
| 振替 | Int32の0・負額を許し、移動元と先が同じなら操作時に警告。確認後に即時流用できる | 正整数と双方の権限・有効期間、履歴補完、409・401復帰、書込の明示再送を新版仕様で確認する。[振替画面](../specs/winui/features/transfers.md)・[旧振替の引継ぎ](legacy-database.md#振替データの引継ぎ) |
| 残高・支払メモ | 日末の登録残高、任意評価額、翌日からの推算、確認日の反映、メモの一括保存 | 日末境界・0円と未知・推算値の表示・エラーと復帰を照合する。旧版の一括保存を新版のAPI粒度へ前提として持ち込まない。[残高](../specs/winui/features/balances.md)・[支払メモ](../specs/winui/features/payment-memos.md) |
| 分類・収支・為替・内訳 | 年・月、分類／支払方法、人物の部分一致／完全一致、按分、明細／グループ切替。USDは月末に近い中値で換算 | 集計・内訳を実装する際に、条件の引継ぎ、会計合計と参考額の差、対象者0人、負額・小数の按分、為替の欠損を照合する。現在の判断は各新版正本を確認する。[旧計算](../legacy/calculation-contract.md)・[画面台帳](../specs/winui/screen-inventory.md) |

実装前は旧版のDesignerで表示・Tab順を確認し、イベントとSQL呼出まで照合する。DB側では旧一覧に表示されないレコードやNULL・旧キーを直接確認する。旧版の確認手順、コード・台帳との差分履歴は以下を参照する。

- [旧版の操作ガイド](../legacy/user-guide.md)・[手動確認](../../tests/legacy-manual-checks.md)・[テスト台帳](../../tests/README.md)
- [過去の横断比較と実装照合](../history/README.md#新旧比較と新版の検証)

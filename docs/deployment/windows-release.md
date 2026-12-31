# Windows製品リリース（運用者用）

[配布仕様 DEC-526](../architecture/winui.md#製品配布更新削除dec-526)と[未署名ビルド](../../deploy/windows/README.md)に従う。通常のPR・pushでは署名も公開もしない。リリースを実施する権限・承認を得た運用者のみ、以下を使う。

## 一度だけ行う準備（PRでは行わない）

1. `main` を保護し、署名用GitHub Environment `windows-signing` のDeployment branches and tagsを **Selected branches and tags → Branch: main 1件だけ** にする。空欄・全ブランチ・`main` というタグ・ワイルドカードでは署名できない。利用可能ならEnvironmentに承認者を設定する。実行者と承認者を分ける場合は自己承認を禁止する。単独運用ではこの仕組みが二者承認を保証するわけではない。
2. コード署名用・有効期間5年・Subject `CN=Monetail` の自己署名証明書を用意する。公開CERのDERに対するSHA-256指紋を、証明書を管理する担当者が独立に確認して控える。秘密鍵を含むPFXとパスワードは以下の **Environment secretsだけ** に置く。同名のRepository/Organization secrets・variablesは作成しない。PFX、パスワード、NASの情報をIssue・PR・手動実行の入力欄へ書かない。
   - Secrets: `MONETAIL_PFX_BASE64`（PFXのBase64）、`MONETAIL_PFX_PASSWORD`。
   - Variables: `MONETAIL_SIGNER_SHA256`（DERの64桁16進指紋）、`MONETAIL_TIMESTAMP_URL`（運用者が承認したRFC 3161タイムスタンプサービスのHTTPS URL）。
3. 最初の製品タグは `v1.0.0`。以降は版を上げ、既存の配布タグは移動・削除しない。タグの更新・削除を制限するruleset等を運用側で設定する。CIは同一実行中に再照合するが、管理者・第三者による変更とGitHub APIの複数リクエストを原子的に制御することはできない。

## 手動実行と公開境界

- 対象となる既存タグが `main` の履歴上にあり、その**同じコミットSHA**で `main` へのpushに対する `Tests` と `Windows unsigned package` が成功していることを確認する。PRの成功、別SHAの成功、ルールセット上の「保護済み」だけでは代用できない。対象コミットでパッケージ検証が実行されていない場合は停止する。
- [Release Windows](../../.github/workflows/release-windows.yml) のRun workflowでブランチに **main**、入力に既存の製品タグを選ぶ。**この操作は署名に加えて、確認を通過したBundleと公開CERをGitHub Releasesで一般公開する要求である。** Environment承認を使う場合は、タグ・対象コミット・CI・予定した版を確認してから許可する。
- 署名情報を持たないジョブで対象SHAから未署名Bundleを再構築し、両アーキを検証する。署名・公開ジョブはタグの製品コードを実行せず、手動実行時の `main` 上の制御スクリプトを使う。ステップ間で受け渡す対象を指定し、ファイルのSHA-256を照合する。
- 署名はGitHub提供の使い捨てWindowsランナーでのみ実施する。SignToolでBundleを署名し、予定の証明書・署名・タイムスタンプを検証する。自己署名の検証に必要な公開CERの一時的な信頼はこのランナーに限り、処理後に取り除く。利用者PCへの信頼登録とは別。秘密鍵やPFXを成果物・キャッシュへ保存しない。
- 公開用権限でも既存版・下書き・タグ・CIを再確認する。新規の下書きに **`Monetail_<Version>.msixbundle` と `Monetail.cer` のみ** を載せ、再びタグ、下書きID、資材名・SHA-256を照合してから公開する。既存Releaseの上書き・タグの自動作成・自動リトライはしない。Env未作成・設定不足・通信障害・検証失敗は停止とする。アップロードや公開の応答を失った場合はReleaseと資材を直接確認する。失敗した下書きを自動で削除・再利用しない。

## 配布先・端末で別途行うこと

ここまでのActionsはNASに接続しない。配布担当は公開物の署名とCER指紋を照合し、版付きBundleと公開CERをHTTPS配布先に置いて確認してから、[App Installer生成手順](../../deploy/windows/README.md)で配布先の実URL・同じタグに合わせた `Monetail.appinstaller` を用意し、最後に固定URLのファイルを更新する。CIの予約済みURLは配布しない。

利用者は正当なCERであることを別経路で確認して、ローカルコンピューターの「信頼されたユーザー」へ登録する。証明書の更新・漏えい対応と実機での初回導入・更新・削除、配布元未到達時の起動やデータ保持は[製品仕様](../architecture/winui.md#製品配布更新削除dec-526)・[未検証台帳](../specs/winui/screen-inventory.md#配布更新アンインストール)に従う。未署名CI・模擬応答のテストではこれらを確認できない。

参考：[GitHub Environment](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)、[SignToolの検証と終了コード](https://learn.microsoft.com/windows/win32/seccrypto/signtool)、[gh release createのタグ・下書き動作](https://cli.github.com/manual/gh_release_create)。

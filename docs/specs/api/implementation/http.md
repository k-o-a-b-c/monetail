# API実装台帳：共通HTTP境界・認証認可・通信

[API仕様・実装台帳の入口](../README.md#3-機能別の実装状況契約参照先)。本書は現行実装との差分・検証事項を管理する。外部契約はリンク先の正本を参照し、未確認事項は実装済みと扱わない。 [共通JSON・業務契約](contracts.md)および[認証固有差分](auth.md)も必要な範囲で参照する。

## 実装差分・検証事項

### 業務APIの認証・認可の単純化（DEC-362・363・利用者確認済み）

正本は[共通HTTP境界・認可](../common/http.md#共通http境界認可)・[読取整合性](../common/concurrency.md#読取整合性)。

- **読取GET**：家計簿の一覧と個別、人物・科目・支払方法・参加者・招待の一覧、レシート・振替の一覧・詳細・候補・自動補完は受付時の認証結果を使用する。所属・権限は必要な範囲で一度確認し、返却直前には再照会しない。複数SQLの参照と認可は同じ読取スナップショット、単一SQLで完結する家計簿個別・通常一覧はその文で整合させる。家計簿一覧の管理行の初期化だけは従来どおり原子的に行う。共通税率GETは従来どおり家計簿参加を要求しない。API/Windowsの成功DTOやエラー形式は変更しない。
- **書込・開く・招待受領**：本人はHTTP受付の認証結果を使用する。本文読取前の基本認可が必要な入口ではこれを残し、書込トランザクションを開始した時点の所属・役割・本人対応から、対象の個別権限、再送・版・保存を判定する。同一トランザクションの確定直前や競合応答用に本人・権限を再照会しない。招待previewは単一SELECTで参加状況と招待を取得し、acceptの有効期限、使用・取消状態と参加の原子性を維持する。認証・全体アカウント管理固有の本人確認は変更しない。支払メモのGET・PATCHも同じ境界を使用する。

### 応答圧縮の標準化（DEC-448）
正本は[形式と選択](../common/http.md#形式と選択)・[応答形式](../common/http.md#応答形式が受理されない場合)。API側は認証済みBearerの非秘密業務ルートだけでASP.NET Core標準の応答圧縮を適用する。対象のMIMEはJSONとProblem Details。API独自のq値パーサー・400/406・書込確定前チェックは廃止した。採用版[11.0.1](https://github.com/dotnet/aspnetcore/blob/v11.0.1/src/Middleware/ResponseCompression/src/ResponseCompressionProvider.cs#L97-L124)がワイルドカードで明示拒否したzstdも選び得る組み合わせだけ、標準型付きヘッダーで除外する（[RFC 9110 §12.5.3](https://www.rfc-editor.org/rfc/rfc9110.html#section-12.5.3)）。[実HTTP・境界テスト](../../../../tests/README.md#apiのhttp圧縮)で業務本文・再送、認証方式と招待の除外、要求の上限と拒否を確認する。業務エラー形式は[共通契約台帳](contracts.md#problem-detailsdec-444)、Windows Clientの受信対応は下記DEC-398を参照。

### 圧縮開始サイズ（DEC-447）
正本は[形式と選択](../common/http.md#形式と選択)。APIは応答の1 KiB閾値と全体バッファリングを設けず、既知長・不明長とも標準機能で出力する。要求の受理に下限はない。Clientの要求圧縮の最適化と実配備での性能測定は未実施。

### HTTP圧縮（DEC-394・API側実装済み）

正本は[HTTP本文の圧縮](../common/http.md#http本文の圧縮)。APIは有効なBearerの対象JSONにzstdを適用し、応答形式の選択、認証などの境界拒否の優先順位、受信・展開後各64 KiB、RFC 9659の最大8 MiBウィンドウを共通HTTP境界で扱う。応答形式の選択は上記DEC-448に対応し、DB確定から分離した。レシート・振替の本文なし成功は従来どおり返す。家計簿一覧GETは管理行を必要時に初期化する。業務DELETEの要求圧縮は拒否し、本文を操作に使用しない（下記DEC-422）。Windows Clientの業務応答は下記DEC-398に対応。検証は[テスト記録](../../../../tests/README.md#apiのhttp圧縮)を参照。

### Clientの通信制限（DEC-398）

Webの家計簿招待における業務3経路の対応は[Web台帳](../../web/screen-inventory.md#家計簿招待参加確認)を参照する。

正本は[Clientの通信制限](../common/http.md#clientの通信制限)。Windows Clientに接続済みの業務44操作で、成功・エラーの受信本文・展開後本文の上限を各16 MiB、要求の送信から本文受信・展開までを10秒とした。家計簿、人物・科目・支払方法、参加者、レシート・振替および税率は `Accept-Encoding: zstd, identity` を指定し、招待の一覧・発行・取消は非圧縮に限る。認証は固有契約のまま。上限ちょうどは受理し、超過・切断・形式不正は応答異常とする。正しい応答でない限り、作成済み・権限変更と判断しない。

Windowsの本文付き18操作には[送信前検証（DEC-531）](../common/http.md#clientの通信制限)を適用した。正規化・シリアライズ済みのUTF-8本文が65,536バイトを超えた場合は認証更新も業務要求も送らない。上限ちょうどは送信でき、認証による再送でも同じ本文を使う。要求は非圧縮のまま。正常なHTTP境界413・415は今回の拒否とし、不正なJSONや別種の業務エラー本文を確定拒否としない。既存画面での操作と未接続範囲は[画面台帳](../../winui/screen-inventory.md)を参照。残高・支払メモはWindowsからの接続時に適用する。

### リソース消費対策の実装時検証（DEC-478）

[OWASP API Security Top 10 2023 API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/) を参照し、認証・業務APIの既存の本文サイズ、展開上限、回数、全件取得・ページング、Client受信上限・タイムアウトを維持する。実装時に大量データの全件取得・月指定一覧・一括書込・推算残高計算、同時要求について負荷試験を行い、応答時間・CPU・メモリ・DB負荷・既存制限の有効性を確認する。必要な追加制限は測定結果に基づき利用者に確認し、ASP.NET Core標準の要求タイムアウト・同時実行数制限を優先する。現時点では新たな制限値やページングを確定しない。[レシート月一覧](../../../../tests/Monetail.Api.Tests/ReceiptListPerformanceTests.cs)・[振替月一覧](../../../../tests/Monetail.Api.Tests/TransferMonthListPerformanceTests.cs)・[登録残高](../../../../tests/Monetail.Api.Tests/BalanceListPerformanceTests.cs)の合成10万行と、[推算](../../../../tests/Monetail.Api.Tests/BalanceEstimatePerformanceTests.cs)の大量履歴で、取得件数・実行計画またはSQL回数・応答時間を測定済み。A-14の[同時参照・一括書込](../../../../tests/Monetail.Api.Tests/BalanceMixedLoadTests.cs)は隔離SQLiteの10万行で同じ月のGET 3件と58行のPATCH 1件を同時に発行し、一覧に新旧データが混在しないことを確かめる。記録するCPUとメモリはテストプロセスの値で、割当量・プロセスの起動以来の最大使用量は各要求のピークではない。本番機・長時間の継続負荷や飽和点の測定は未実施。

### HTTP境界エラーの優先順位（DEC-482）

正本は[共通HTTP](../common/http.md#本文上限と拒否)。要求圧縮形式・本文上限・展開破損・Content-Typeの複数不備に固定の優先順位を要求せず、標準処理を優先する。単独不備のHTTP状態、実際の415拒否理由に応じたAccept-Encoding／Accept-Patch、未対応圧縮の非展開、逐次上限検出、認証・回数制限・認可、チャレンジ非消費、業務データ・成功再送記録の非変更を検証する。複合不備について特定の境界エラーだけを必須とするテストは見直し、認証固有の検証順とOAuth応答、業務検証段階は維持する。コード変更・実行検証未実施。

### PATCH対応形式の通知（DEC-479）

認証・全体アカウント管理・業務APIのPATCHのContent-Type欠落／未対応メディアタイプによる415に `Accept-Patch: application/json` を追加する。正本は[共通HTTP](../common/http.md#patchの対応形式通知)。全PATCH経路で共通のHTTP境界を優先し、圧縮形式拒否の415の `Accept-Encoding` との区別、他メソッドへの非適用、既存の認可・検証順・正常応答・DB非変更を検証する。通知専用OPTIONS・新規パッチ形式・Client自動再送は追加しない。認証・全体アカウント管理は[工程2-B](auth.md#auth-implementation)で対応。業務APIは共通の本文判定で実装。受理するメディアタイプは下記「要求Content-Type」を参照。4業務PATCH経路について、メディアタイプ不適合の415だけにAccept-Patchを付け、圧縮形式による415ではAccept-Encodingだけを付けることをHTTPテストで確認する。

### 本文不要操作・Decimal文字列（DEC-403・440・442）

本文不要の認証・業務APIではClientは本文を送信せず、APIは本文を操作入力として使用しない。非空本文のみを理由とする拒否・独自読み捨ては不要とし、Kestrelの標準処理を優先する。DELETEはDEC-422のクエリ契約に従う。本文なし・0バイト・`{}`・`null`・空白・非JSON・サイズ不明の本文で、HTTP境界の制限を満たす場合に操作・認可・再送結果が本文に依存しないこと、サイズ上限・圧縮拒否・認証／認可の既存契約を検証する。Decimal文字列は同値の入力表記を許容し、応答は標準十進表記とする。出力専用の末尾ゼロ除去を不要とし、標準の数値文字列出力を優先する。入力の厳密な表現可能性検証と要求ハッシュの既存互換性は維持する。レシート・税率履歴のAPI／Clientで先頭符号・前ゼロ・小数点のみの不正値・指数・空白・JSON数値・表現不能値・負のゼロ・小数末尾ゼロ・`null`、正確な数値の保持・再送／無変更判定・版競合との優先順位を照合し検証する。正本は[JSON・クエリ](../common/validation.md#jsonクエリ)・[数値](../common/validation.md#数値)。既存業務GET・家計簿を開く2つのPOST・招待取消DELETEは、非圧縮本文の有無や内容を検証しない。家計簿・アカウントの選択はパスと認証済み本人による。更新版を使うDELETEは下記DEC-422に対応。Decimal文字列の全面的な入出力適合は別工程。

### ClientのHTTP境界エラー・JSON文字コード（DEC-406・DEC-408）

正本は[共通再送](../common/retries.md#clientの再送通信失敗)・[JSON・クエリ](../common/validation.md#jsonクエリ)。圧縮データ不正400・413・415の通知、自動再送／非圧縮への自動切替なし、認証状態・入力保持、業務JSON本文のない拒否、過去の結果不明要求との区別を検証する。BOMなしUTF-8の要求・応答、charset省略／UTF-8／他の文字コード、BOM・不正UTF-8・置換なし、展開後の検証、段階4の400（項目特定不要・latest省略）、応答異常時の結果不明処理をAPI／Clientで照合する。認証・業務APIとも[RFC 8259 §§8.1–8.2](https://www.rfc-editor.org/rfc/rfc8259.html#section-8)のUTF-8・送信BOM禁止と既存の受信BOM拒否を維持する。`System.Text.Json` と厳密な `UTF8Encoding` 等の標準機能を優先し、標準処理で保証できない箇所のみ追加検証する。キー・値・入れ子・未使用項目も含む不正UTF-8／不正Unicodeの拒否、置換なし、認証固有の応答・検証順序を確認する。業務APIの本文あり全実装経路の要求読取は、既存64 KiB読取上限と標準の型付きContent-Type、Utf8.IsValid、JsonDocument（重複キー拒否・全階層の文字列展開）に対応。BOM・不正UTF-8・非UTF-8のcharset指定・不正サロゲートを拒否し、HTTP境界の413・415、圧縮展開、認証固有処理は維持する。Windowsは実装済み業務操作のJSON成功応答・Problem Detailsでメディア型とUTF-8を確認し、未知項目を含む重複キー・不正なUnicodeを拒否する。通常の本文なしHTTP境界拒否はJSONを要求しない。旧保存空文字、成功応答形式、候補検索、競合認可、ID生成の共通化は既存契約の移記であり、新規実装要件は追加しない。

### HTTP境界・応答処理の補足（DEC-409〜415）

正本は[HTTP圧縮](../common/http.md#http本文の圧縮)・[JSON・クエリ](../common/validation.md#jsonクエリ)・[共通エラー本文](../common/errors.md#業務エラー本文)・[Clientの再送・通信失敗](../common/retries.md#clientの再送通信失敗)。圧縮データ不正の本文なし400と正常な業務400・不正な400応答の識別、認証／回数制限／要求圧縮／本文上限等の境界拒否、業務エラー、本文なし成功、Accept-Encodingの標準動作（DEC-448）、Clientのzstd/identity指定、想定外HTTPエラー・未定義の成功状態・不正JSON／展開失敗時の入力保持と結果不明・同一再送を検証する。本文不要操作で既知／不明長の本文を操作に使用しないこと（DEC-442）、既存HTTP境界の維持、JSON成功のapplication/json・Problem Detailsのapplication/problem+json、charset、圧縮時のContent-Type保持、正しいUnicodeエスケープ・絵文字・単独／不正サロゲート（キー・値、入れ子を含む）の段階4拒否と置換なし、応答異常を検証する。独自JSONパーサー・独自ヘッダー・新規エラーコード・GET専用本文上限は追加しない。現行の64 KiB制限は `PasskeyWeb.cs` のPOST・PATCH・PUT・DELETEおよび対象圧縮要求に適用されており、GETは標準サーバー制限に委ねる。`LedgerRateLimits.cs` は `CurrentSession` がないCookie・Bearer要求をアカウント枠に計上しない。既存条件の回帰を確認する。機能別の業務契約は維持する。APIの圧縮・形式選択の検証は上記の実装記録を参照。実装済みの本文不要操作は上記のとおり。Windows受信側は上記DEC-398・406を参照。送信側のHTTP境界拒否の通知と復旧は別途対応する。

### 401の認証ヘッダー（DEC-416）

正本は[認証共通契約](../auth/security.md#401応答の認証ヘッダー)。

- **工程2-Aで対応済み**。認証の受付時に、Cookie・Bearer両対応の保護APIは `WWW-Authenticate` に `Bearer` または `Bearer error="invalid_token"` を返す。業務APIの受付時認証も同じチャレンジを使う。空のAuthorizationや未対応方式からCookieに切り替えず、通常の権限不足403・認証障害500／503と区別する。Cookie専用経路とOAuthにはそれぞれの契約を適用する。[認証実装台帳](auth.md#auth-implementation) · [工程2-Aの検証](https://github.com/k-o-a-b-c/monetail/blob/9c038730291e5d946b5fe93ad518c5190c7ae143/tests/README.md#認証apiの共通http境界工程2-a)
- 業務の受付後に旧401 `authentication_changed` を生成する経路は設けない。認証済み要求の処理中にセッションだけが失効しても業務書込を取り消さず、次の要求を受付のチャレンジで拒否する。参加解除・降格は別に、書込トランザクション内の業務認可に従う。

### 405のAllowヘッダー（DEC-417）

正本は[共通HTTP境界・認可](../common/http.md#共通http境界認可)。現行 `PasskeyWeb` は標準の `UseRouting` を使用し、振替APIテストに未対応メソッドの405・非変更確認がある。標準ルーティングの405に正しい `Allow` が付くこと、既存の認証・認可・404・非変更が維持されることを確認する。家計簿一覧・作成のパスに対し、標準の405でAllowがGET・POSTのみとなることをHTTPテストで確認する。全パスのAllowを列挙する独自処理は設けない。独自メソッド管理や業務エラーコードは追加しない。

### 作成成功のLocation（DEC-418）

正本は[共通HTTP契約](../common/http.md#作成成功のlocation)・[家計簿API第5節](../features/ledgers.md#5-成功応答識別と並び順)。家計簿の作成201は個別URLを返し、Windows ClientはLocationの家計簿IDが応答一覧に含まれることを検証する。成功再送200は空でない一覧を検証する。異常応答は結果不明として入力・要求IDを保持し、個別GETは追加しない。一覧GETは空一覧を受理する。一覧GET・作成POSTの成功応答では[共通JSON契約](../common/validation.md#clientの応答検証)に従ってContent-Type・charsetと全階層の文字列を検証し、妥当な未知項目は無視する。レシート・振替のLocation契約は各APIを参照。

### 要求Content-Type（DEC-419・437・468・473）

正本は[共通入力・検証](../common/validation.md#jsonクエリ)。業務APIのJSON本文をapplication/jsonに限定し、欠落・他のメディアタイプは415、既存の文字エンコーディング不正は400とする。既存の圧縮境界・本文不要操作・認証固有の契約を維持する。認証・業務APIとも標準のHTTPメディアタイプ／charset解析機能を優先し、現行のapplication/json限定・欠落／未対応415・文字エンコーディング不正400を維持する。標準の `HasJsonContentType` のみでは +json も許容するため、必要な許可条件は残す。OAuthフォーム・WebAuthn標準オブジェクトの固有契約には独自検証を機械的に適用しない。全業務書込・認証独自JSONの受付処理、Clientの415通知、非変更を照合・検証する。業務側のJSON本文を使う経路は共通HTTP境界で標準型付きヘッダー解析を使い、application/json以外を415で拒否する。本文不要のDELETEは対象外。文字エンコーディング不正の段階4検証・Clientの対応は別項目で管理し、この変更では完了扱いにしない。

### 415のAccept-Encoding（DEC-420）

正本は[HTTP本文の圧縮](../common/http.md#本文上限と拒否)。HTTP圧縮実装時に、未対応・多重圧縮と圧縮対象外の415で要求の受理可能形式を通知し、Content-Type不適合の415には付与しないことを検証する。本文省略時の通知、DEC-482の境界エラー相互の優先順位、Clientの自動再送・自動切替禁止を維持する。圧縮理由の415のヘッダーを実装し、対象内外・多重圧縮およびContent-Type不適合との区別をHTTPテストで検証する。

### 429・503のRetry-After（DEC-421）

業務APIの正本は[共通HTTP契約](../common/http.md#retry-after)・[共通再送](../common/retries.md#clientの再送通信失敗)。`LedgerRateLimits` は標準固定窓の拒否メタデータ（[.NET 11.0.1](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Threading.RateLimiting/src/System/Threading/RateLimiting/FixedWindowRateLimiter.cs#L217-L229)）から残り時間を取得し、秒単位に切り上げて本文なし429に付与する。[既存の回数制限テスト](../../../../tests/Monetail.Api.Tests/LedgerRateLimitTests.cs)で書込20回・参照120回の各枠と、別アカウント・別枠の独立を確認する。業務処理・認証の障害500／503には付与しない。業務処理の500／503本文は[共通Problem Details](contracts.md#problem-detailsdec-444)に対応。

[認証共通契約](../auth/security.md#retry-after)のDEC-465は対応済み。工程2-AでOAuth認可・交換を含む認証共通IP枠に、工程2-Cで自己登録開始の追加IP枠（DEC-455）に付与した。両枠は独立し、`AuthenticationAttemptLimiter` が標準の拒否メタデータから残り秒数を切り上げる。チャレンジ容量超過429・認証障害500／503には付与しない。[認証の実装・検証](auth.md#auth-implementation)を参照する。

### DELETE要求のクエリ化（DEC-422）

正本は[DELETE要求](../common/validation.md#delete要求)。実装済みの人物・参加者・科目・支払方法・レシート・振替の削除はAPIとWindows Clientを同時に更新。本文不要、更新版は単一の `revision` クエリ、レシート・振替だけが [Idempotency-Key](../common/retries.md#idempotency-keyヘッダー) を使う。旧形式だけの要求は拒否する。参加・基本権限・本人除外禁止の順序を保ち、入力の不備は対象や現在版の照合より前に通知する。既存の再送記録に使ったUUID値とハッシュは変えない。招待取消は従来どおり版・要求IDなし。この6経路のWindows側は、新しい400入力エラーを確定拒否として採用する前に、未知項目を含む全階層のキー・文字列が正しいUnicodeであることを検証する。[家計簿DELETE](ledger-management.md#家計簿apiの未対応差分)も本文不要で行版をクエリに指定し、要求IDや専用再送保証を持たない。異内容再送の422への切替と要求IDヘッダー化は[共通業務契約](contracts.md#要求idの不一致再使用dec-445)に対応。業務エラー形式は[共通契約台帳](contracts.md#problem-detailsdec-444)を参照。

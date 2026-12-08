# ScopePilot MVP

ScopePilotは、受託Web診断の事前探索と診断対象リクエストの整理を支援するWindowsアプリです。

画面写真付きの操作手順は[ユーザーマニュアル](docs/ScopePilot-user-manual.html)を参照してください。APIドキュメントから下書きを作り、Burp Suite Professionalで能動スキャンして結果を戻すまでの通しの手順は[API診断手順書](docs/ScopePilot-api-diagnosis-procedure.html)にまとめています。

## Burp Suite Professionalへのファイル引き渡し

「案件設定」でBurp Suiteのエディションを「Professional」に設定し、案件の許可Originと禁止操作を入力します。エディションは案件ごとに保存され、従来の案件はCommunityで開きます。ProfessionalではScopePilotが対象を整理し、担当者がBurp上で通信を選び、送信・診断を行います。

1. **Web通信を取り込む場合**は「Web通信ファイルの取込」を選びます。BurpのHTTP履歴で対象の行を選び、右クリックの「Save items」でXMLに保存します。ScopePilotの「通信取込」→「通信ファイルを取り込む」で開きます。HAR・JSONL・URL一覧TXTも使用できます。「候補レビュー」で代表URL、メソッド、記録されたロールを確認し、引き渡す候補を採用します。この取込と出力はオフラインで行えます。[PortSwiggerの通信保存手順](https://portswigger.net/burp/documentation/desktop/tools/message-editor#save-item)
2. **API仕様書を使う場合**は「APIドキュメント」を選び、下記の手順で下書きを生成・レビューします。生成時には選択したCodex CLIまたはClaude Code CLIとログインが必要です。仕様書はそのAIに渡されます。
3. **ファイルを出力**するには「Burpへ引き渡し」→「Professional用ファイルを出力」を押します。Webでは `professional-checklist.tsv`、APIでは `api-request-checklist.tsv`、`api-requests.json`、採用した下書きの `requests/*.http` が出力されます。どちらにもScope設定の `burp-professional-scope.json` と手順の `README.txt` が付きます。
4. **Scopeを読み込む**には案件専用のBurpプロジェクトを開きます。既存プロジェクトでは現在のScope設定を保存し、Scopeに連動するLive taskを一時停止します。Settings右上の「Manage global settings」の横のメニュー（⋮）→ Project settings → Load project settings でScopeのJSONを読み込み、Target → Scopeでプロトコル・ホスト・ポート・パスと除外設定を確認します。BurpはScopeのFileをクエリを含めて照合するため、各ルールはパスの後ろに任意のクエリを許します。パスのうち値が入れ替わる区切り（数値、UUID、日付、16文字以上の英数字のID、`ORDER_ID` や `<TOKEN>`・`{id}` のような仮値）は、その1区切りだけに当たる `[^/]+` にします。区切りをまたぐ形やホスト全体には広げず、ホストとポートは許可Originのままです。Webでは候補をまとめるときと同じURL構造の類似URLが、APIでは仮値を実際の値に置き換えた要求が範囲に入ります。広げた区切りは作業表の `GeneralizedSegments` 列と `README.txt` の「パスの区切りを広げたルール」に記録します。同じパスに対するメソッド、クエリ、ロールの区別には作業表を使います。[PortSwiggerの設定管理](https://portswigger.net/burp/documentation/desktop/settings#managing-settings) · [Scope設定](https://portswigger.net/burp/documentation/desktop/tools/target/scope)
5. Webでは作業表とBurpのHTTP履歴を照合して対象通信を選びます。APIではRepeaterのタブ右の ＋ → New HTTP tab で新しいタブを開き、Rawエディターで右クリック → Paste text from file で `.http` を読み込みます。新しいBurpプロジェクトではRepeaterにタブも ＋ もないため、先にProxy → HTTP historyなどの要求を1件右クリック → Send to Repeater してタブを作ります（Burp Suite Professional v2026.11.3で確認）。接続先はRepeater右上のTarget（鉛筆アイコン）でHost・Port・Use HTTPSを確認し、認証と仮値を補完して、担当者が送信を判断します。Repeaterの要求は右クリック → Scan で能動スキャンできます。多数の `.http` をまとめて取り込む場合は、下記の「Burpへの取り込みを補助するツール」を使えます。[Repeaterのタブ操作](https://portswigger.net/burp/documentation/desktop/tools/repeater/managing-tabs) · [ファイルからの読み込み](https://portswigger.net/burp/documentation/desktop/tools/message-editor#paste-from-file)
6. **Burpの所見を取り込む**には、BurpのTarget → Site mapで対象ホストを右クリック → Report issues を選び、形式にXMLを選んで保存します。要求と応答は含めなくてかまいません（ScopePilotは読み取りません）。ScopePilotの「診断所見」→「Burp所見XMLを取り込む」で開きます。この操作はProfessionalの案件で表示されます。各所見の `host` と `path` から対象URLを作り、許可Originの中の所見だけを取り込みます。許可Originの外の所見は取り込まずに除外し、件数と一覧（ホスト、パス、所見名）を「診断所見」画面の注意欄と実行ログに表示します。XMLの形式が不正な場合や、所見の必須項目・識別番号・URLが不正な場合は、従来どおり取込全体を中止します。取り込んだ所見は分類「Burp Suite」、状態「要確認」で追加し、深刻度・確信度はBurpの値（High、Firmなど）のまま表示します。同じホストと識別番号（serialNumber）の所見は再取込しても重複しません。ファイルは16,777,216文字（16M文字）までです。
7. 「案件レポートを出力」で、許可範囲・制約・採用候補・所見をJSON・HTML・TSVに保存します。APIモードでは、採用した下書きの一覧（メソッド、URL、操作名、出典、適用した基準、ロール、要補完の値が残っているか）もJSON・HTMLと `api-request-review.tsv` に入ります。ヘッダーと本文は載せず、URLのクエリのうちtokenやpasswordなど秘密らしい名前の値は `***` にします。所見0件でも出力できます。

## APIドキュメントモード

案件設定の「入力モード」で「APIドキュメント」を選ぶと、Codex CLIまたはClaude Code CLIが読み込んだ文書を解釈し、リクエストの下書きを作成します。

1. 入力モードで「APIドキュメント」を選び、診断を許可されたOriginを設定します。
2. 「ドキュメントを選択」でOpenAPI / SwaggerのJSON・YAML、Postman Collection、Markdown・HTML・TXTのAPI仕様書を読み込みます。対象はテキスト文書で、上限は250,000文字です。PDF・Wordはテキストへ変換してから読み込んでください。
3. 実際の環境のAPIベースURL（例: `https://api.example.com/v1`）、AI、対象ロール、参照するガイドラインを設定します。選択した基準は次回の生成に使われます。文書のservers/hostより、このベースURLを優先します。通信数上限は生成件数の上限として、実行時間はAI生成時間の上限として適用します。
4. 「APIリクエストを生成」を押します。選択したAIのCLIがインストール・ログイン済みである必要があります。APIモードの生成時にBurp、Node.js、Playwright MCPの準備は不要です。
5. 「APIリクエスト」で仕様書の該当箇所と抜粋、適用したガイドラインとその理由、仮値を確認します。メソッド・URL・ヘッダー・本文を必要に応じて編集し、Burpへ渡す下書きを採用します。生成直後は全件未採用です。編集は「編集を保存」または「案件を保存」で保存します。
6. 「Burpへ引き渡し」で、Communityは「HTTPリクエストを出力」、Professionalは「Professional用ファイルを出力」を押します。採用したリクエストを個別の `.http`、出典付き `api-requests.json`、`api-request-checklist.tsv` へ出力します。Communityでは「選択したHTTPをコピー」も使用できます。
7. Burp Repeaterの新しいタブへ `.http` を読み込み（上記5.の手順）、JSONのURLに合わせて接続先のTLS・Host・Portを設定します。認証情報、仮値、案件の操作制限を確認したうえで送信を判断します。まとめて送る場合は下記のツールを使えます。

### Burpへの取り込みを補助するツール

`tools` フォルダーに、Burp Suite Professionalへの取り込みを補助するNode.jsのスクリプトがあります（ビルド出力の `tools` にもコピーされます）。どちらも対象に固有の値は持たず、ScopePilot本体からは呼び出しません。Node.js 18以降が必要です。

**burp-send-requests.cjs**：ScopePilotが出力した `requests/*.http` の置換値（`<NAME>` の形）を補完し、BurpのProxy経由で順に送ります。送った要求はProxy → HTTP historyに残るので、まとめて選んで右クリック → Scanで能動スキャンできます。置換値は利用者が指定し、足りない置換値があると1件も送らずに止まります。`.http` のHostと `--origin` が違う場合も止まります。

```powershell
$env:TARGET_PASSWORD = '（診断用アカウントのパスワード）'   # この画面の中だけで設定する
node tools\burp-send-requests.cjs --requests <出力フォルダー> --origin https://api.example.com `
  --proxy http://127.0.0.1:8080 --ca <BurpのCA証明書.der> `
  --set EMAIL=tester@example.com --set-env PASSWORD=TARGET_PASSWORD `
  --capture TOKEN=0001:token --values values.json --log send-log.jsonl --dry-run
```

- `--set NAME=値`（秘密でない値）、`--set-env NAME=環境変数名`（パスワードなど）、`--values`（`{"VIN":"..."}` 形式のJSON）で置換値を与えます。
- `--capture TOKEN=0001:token` は、0001の応答JSONの `token` を取り出し、以降の `<TOKEN>` に使います（`data.access_token` のようなパスや `header:名前` も指定できます）。取り出した値はメモリーにだけ置きます。
- `--dry-run` で送る順番と足りない置換値だけを確かめてから、外して実行します。`--only 0001,0005` で番号を絞れます。
- HTTPSの対象では、Burpの「Import / export CA certificate」で書き出したCA証明書を `--ca` に指定します（使えない場合だけ `--insecure-tls`）。
- `--log` の記録は番号・メソッド・パス・状態・サイズだけで、置換値や応答本文は残しません。

**burp-scope-proxy.cjs**：Burpの上流プロキシとして動き、`--allow` で指定した宛先だけを中継し、それ以外を403で拒否して記録します。Burpが実際に送った要求の数と、対象以外へ送っていないことを後で確かめたいときに使います。BurpのSettings → Network → Connections → Upstream proxy servers で「Override options for this project only」をオンにし、宛先 `*` を `127.0.0.1:18492` へ送るルールを追加します。

```powershell
node tools\burp-scope-proxy.cjs --allow https://api.example.com --port 18492 --log scope-proxy.jsonl
```

HTTPSの宛先はCONNECTのトンネルとして中継するため、記録できるのは宛先とバイト数だけです。PortSwigger宛ての通信（更新確認、telemetry、Collaborator）も拒否されます。

テスト: `node --test Tests/node/burp-tools.test.cjs`

生成は文書に記載された通常利用のリクエストを下書きにする処理です。実際の通信・応答・診断所見として扱いません。認証トークンなどは置換値を使用し、文書にない実データのIDや値は未解決項目として記録します。外部 `$ref` の取得やmultipart・バイナリの補完は行わず、生成の制約へ記録します。大きい仕様書はAIの出力上限に収まらない場合があるため分割してください。

読み込んだ文書は選択したAIへ渡され、案件JSONと実行履歴へ保存されます。バックアップにも含まれます。生成し直すと下書き一覧と採用状態が置き換わります。失敗や停止では、既存の下書きを保持します。実行履歴ではAPI実行ログ・生成結果・生成サマリーを参照し、同じ文書を現在の許可範囲で再生成できます。

Codexは `exec --output-schema`、Claude Codeは `-p --json-schema --output-format json` で構造化出力を返します。APIモードではユーザーのMCP登録を使わず、文書を標準入力から渡します。Codexは `--ignore-user-config` 対応版、Claude Codeは `--safe-mode`・構造化出力対応のネイティブ版（通常は `%USERPROFILE%\.local\bin\claude.exe`）が必要です。既存のログインを使用します。Claudeの `--bare` はサブスクリプションのログインを使わないため、この連携では認証を保持する `--safe-mode` とツール無効化を使用します。CLIオプションの出典: [Codex非対話実行](https://developers.openai.com/codex/noninteractive)、[Claude Code CLI](https://code.claude.com/docs/en/cli-reference)。

## ClaudeとClaudeモデルの選択

案件設定の「AIとClaudeモデル」で、次の3つの処理にClaudeを使うかどうかと、使うモデルを選びます。選択は案件JSON（`Ai`）に保存され、次回の実行から使われます。

| 処理 | 選べる方式 | Claudeを選んだときの動作 |
|---|---|---|
| 入力ファイル（APIドキュメント）からのリクエスト推定 | Codex CLI / Claude Code CLI（「文書を読み取るAI」） | 選んだモデルを `--model` で渡します。ツールとMCPは無効です。 |
| クローリング（代表パターンのAI確認） | Codex CLI / Claude Code CLI | 高速GETクローラ（AIなし）の後、Codexと同じPlaywright MCPとBurp MCP（`get_proxy_http_history`・`get_proxy_http_history_regex`だけ）を実行ごとの `claude-mcp.json` で渡します。結果は `codex-result.json` に保存し、取込は従来と同じです。 |
| ガイドライン適合推定 | ルールによる分類 / ルールの後にClaudeで推定 | 候補レビューの［候補を再生成］で、ルールで作った候補の要約（メソッド、URL、応答メタデータ、フォーム項目名）と有効なガイドラインだけを渡します。ツールはなく、対象へは通信しません。採用・除外キャッシュ済み・確認済みの候補とProfessionalの引き渡し候補の採否は変えません。 |

モデルの選択肢は Claude Opus 5.5（既定）、Claude Sonnet 5.5、Claude Haiku 5.5、Claude Fable 5.2、Claude Fable 5.1 です。処理ごとに effort（low・medium・high・xhigh・max、既定は「モデルの既定」で指定なし）も選べ、指定した値を `--effort` と、環境変数より優先される `CLAUDE_CODE_EFFORT_LEVEL` で子プロセスに渡します。CLIがセッション名の生成などの補助処理に使うモデルは、子プロセスの `ANTHROPIC_DEFAULT_HAIKU_MODEL` を選んだモデルにしてそろえます。利用者のCLI設定ファイルは変えません。実際に使われたモデルは各実行ログのCLI出力（`modelUsage`）で確認できます。ClaudeはClaude Code CLIで実行し、認証はCLIのログイン（`claude auth login`）または環境変数 `ANTHROPIC_API_KEY` を使います。ScopePilotはキーを保存・表示・記録しません。設定欄の［Claude接続を確認］と環境チェックで、CLIの有無と認証の状態（ログイン済みか、キーが設定されているか）を表示します。実行ログは実行フォルダーの `claude-run.log`（クローリング）、`api-document-run.log`（リクエスト推定）、`guideline-*/batch-*-run.log`（適合推定）です。

## 現在の実装

- 作業順の左ナビゲーション、画面別の主要操作、共通の状態表示
- 明暗テーマ対応のボタン・チェックボックス・一覧・スクロールバー、サイズ変更可能な一覧／詳細領域
- 候補の1クリック採用、Ctrl+Fで候補検索、Ctrl+Sで案件保存、データがない場合の操作案内
- 案件条件、許可Origin、認証ロール、禁止操作、探索上限の保存
- 保存済み案件の一覧表示と切り替え（通信、候補、所見、判定記録を案件単位で復元）
- 案件ごとの参照ガイドライン選択と、候補選定・AIコンテキストへの連動
- HAR、JSONL、URL一覧TXTの取込
- URLパターン・HTTPメソッドによる代表化
- 同一Method・URLでも認証ロールが異なる通信を保持し、候補根拠とAI入力へ観測ロールを反映
- 今回探索する認証ロールの選択、認証情報を扱わない手動ログイン待機、同一ブラウザセッションでの再開
- CMS記事で使われる英字＋連番、日付スラッグ、数値ID、GUIDの同一テンプレート集約
- 画面確認済みでフォーム・入力点等の手掛かりがない単純GET HTMLを「静的画面候補」として除外候補にする優先度判定
- 候補選択時のURL正規化、メソッド、応答、画面確認状況、選定根拠、参照ガイドラインのシミュレーション表示
- 診断対象候補の代表URLをクリックして既定ブラウザで開く操作
- 候補のURL・分類・理由・ロール検索、採用状態による絞り込み、表示中候補の一括採用・除外
- Windowsのライト・ダークアプリモードへ追従する画面配色とタイトルバー
- 採用候補ごとの「静的と断定できなかった理由」と診断実行時の注意事項
- 認証、権限、ファイル、外部連携、状態変更、API、AI機能、運用・クラウド機能などの初期分類
- Codex、Node.js、Playwright MCP、Burp MCPの環境チェック
- Codex探索ジョブの起動、実行ログ表示、停止
- 環境確認・高速クロール・AI入力整理・Codex確認・結果取込の段階別進捗表示
- Playwrightによる画面探索とBurp経由の通信観測
- 高速GETクローラによるサイト全体のリンク巡回
- `robots.txt`のSitemap指定と同一Originの`sitemap.xml`からのURL発見（既存の上限・禁止操作・許可Originを適用）
- HTTPメソッド、Content-Type、拡張子、URL、クエリ、フォーム、応答ステータス、認証ロールによるAI投入前のパターン分類
- 静的ページ・画像・CSS・JavaScript・フォント等のAI入力除外と、動的代表パターンへの集約
- AI確認対象がない場合のCodex探索自動省略
- 開始URLは静的画面候補に見えても初回のAI確認を省略しない保護
- MFA、CAPTCHA、SSOなどの手動操作待ちと同一ジョブでの再開
- 探索完了後の `observed-requests.jsonl` 自動取込
- Burp MCPの履歴取得が失敗した場合も、保存済みの観測を部分結果として取り込む
- 高速クローラの1回自動再試行、異常終了前の観測データ復旧、再起動時の未完了状態修復、復旧記録の保存
- 候補の採用・除外状態を案件に保存し、次回は採用済みと新規発見パターンをCodexへ渡す
- 案件単位で採用・除外・確認済みの保存記録を一括解除し、観測通信から候補を再判定
- 採用候補からBurp Suite Community Edition用のScope正規表現、代表URL、JSON証跡を出力
- Community Edition向けにScope正規表現を20候補単位へ集約し、専用画面から順次コピーできる手動登録支援とTSV診断作業表を出力
- Codexの探索結果から診断所見、深刻度、確信度、観測根拠、対象URL、制約を取り込み、案件へ保存
- 所見が0件でも出力できる案件レポート（許可範囲、制約、探索カバレッジ、認証ロール、候補、選定理由、注意、所見、参照ガイドライン、APIモードで採用した下書き）のJSON/HTML/TSV出力
- Codexに渡す `engagement.json`、`prompt.md`、`selection-guidance.md`、構造化出力スキーマの生成
- `%LOCALAPPDATA%\ScopePilot` への案件・実行パッケージ保存
- 案件JSON・探索実行・Burp出力・レポートのZIPバックアップ、保存容量集計、選択実行と生成物の確認付き削除
- 案件ごとの探索実行履歴、結果概要・制約・通信数の一覧表示、実行成果物の参照と再試行
- 直前の探索実行と比較した新規・応答変更・今回未観測のリクエストパターン差分
- 探索コンソールの選択コピー、右クリックコピー、ログ全体コピー
- Playwright MCPとPortSwigger MCP stdioプロキシのCodex登録
- バージョン付きWindows x64自己完結型ポータブルZIP、SHA-256、初回起動ガイドの自動生成
- 日本語の利用者別インストーラー、明暗テーマ追従、ショートカット、更新・アンインストール、配置変更時のMCP再登録

高速クロールの全件ログは証跡として保存しますが、Codexには渡しません。ScopePilotが確認対象のリクエストとフォームをアプリ側で代表化し、最大200リクエストパターン・100フォームパターンの `ai-input.json` と短いガイドライン要約だけをCodexへ渡します。Codexは代表的な機能の確認と追加通信の収集を担当し、結果をScopePilotが候補へ変換します。リンク巡回に加えて、利用可能な`robots.txt`とサイトマップから同一OriginのURLを補完的に発見します。未確認HTMLを静的と断定せず、フォーム付き画面、認証・認可境界、API、エラー応答などを残します。選定は一次判定であり、脆弱性や安全性の判定ではありません。

選定基準の出典はWebAppPentestGuidelines、OWASP Top 10:2025、ASVS、WSTG、AISVS、Cloud Native Application Security Top 10、デジタル庁DS-221です。AISVSはAI機能、Cloud Native Top 10は該当構成、DS-221は適用対象の案件に限って参考にします。各出典へのリンクと適用条件は探索パッケージの `selection-guidance.md` に記載します。

## Community EditionでのWeb探索

1. Burp Suite Community Editionを起動し、Proxy Listenerを `127.0.0.1:8080` で待ち受けます。
2. BurpのMCPタブでサーバーを有効にします。
3. ScopePilotの案件設定で開始URLと診断を許可されたOriginを入力します。
4. 「探索」画面で「環境チェック」を実行し、初回は「MCP接続を設定」を押してCodexを再起動します。
5. 「探索を開始」を押します。設定は開始時に保存されます。
6. 手動操作待ちになった場合は、開いているブラウザで操作してから「手動操作を完了して再開」を押します。
7. 「候補レビュー」で採用チェックと判断根拠・注意点を確認します。上下の境界線をドラッグすると一覧と詳細の高さを調整できます。個々の通信は「観測した通信」で確認できます。
8. 「Burpへ引き渡し」で「Scope出力を生成」を押し、20候補ずつ1行にまとめた `burp-scope-combined-regex.txt` の各行をBurpのTarget > ScopeのInclude in scopeへURL regexとして手動登録します。画面の［次をコピー］で1行ずつコピーできます。候補ごとの正規表現は `burp-scope-regex.txt` にあります。
9. 「診断所見」で根拠と制約を確認し、「案件レポートを出力」でJSON/HTML/TSVを保存します。所見0件でも出力できます。
10. 過去の結果や失敗理由は「実行履歴」で確認します。選択した実行のログ、AI入力、Codex結果、探索サマリーを直接開けます。

### Burpの接続先を変える

既定ではBurp Proxyを `http://127.0.0.1:8080`、Burp MCPを `http://127.0.0.1:9876` に接続します。別案件のBurpが8080を使っている場合などは、ScopePilotの起動前に次の環境変数で案件専用のBurpを指定します。値はループバックの `http://127.0.0.1:ポート番号` だけを受け付け、それ以外は開始時にエラーになります。

| 環境変数 | 既定値 | 使う箇所 |
|---|---|---|
| `SCOPEPILOT_BURP_PROXY` | `http://127.0.0.1:8080` | 高速GETクローラ、Playwright MCP、環境チェック |
| `SCOPEPILOT_BURP_MCP_URL` | `http://127.0.0.1:9876` | Burp MCP、環境チェック |

Claudeで探索するとき、Burp MCPに接続できない場合は探索を止めず、Burp履歴を使わずにPlaywrightだけで続行します。開始時のログに「Burp MCP（…）に接続できないため、Burp履歴を使わずに探索します」と表示し、Claudeには結果の制約へ記録するよう指示します。Codexで探索する場合のMCP登録は従来どおりです。

高速クロールで `ERR_PROXY_CONNECTION_FAILED` が表示された場合は、開始URLへ到達できていません。BurpのProxy settingsで `SCOPEPILOT_BURP_PROXY`（既定 `127.0.0.1:8080`）のListenerを有効にし、ScopePilotの「環境チェック」でBurp ProxyがOKになってから再実行してください。通信をBurpで観測できない状態では、Codex探索へ進めず失敗として停止します。

別案件へ切り替える場合は「新しい案件」を押します。現在の案件を保存したうえで、案件設定、観測通信、診断対象候補、手動操作表示、実行ログを新しい案件用に初期化します。保存済みの旧案件ファイルは削除しません。

## ビルドと起動

開発環境などで保存先を変更する場合は、起動プロセスの `SCOPEPILOT_DATA_DIRECTORY` に保存ルートの絶対パスを指定できます。案件・実行履歴・Burp出力・レポート・バックアップ・Playwright出力が同じルートを使用します。指定しない場合は `%LOCALAPPDATA%\ScopePilot` です。既存データを引き継ぐ場合は、アプリを閉じて保存ルートの内容を新しい場所へコピーしてから、この環境変数を設定して起動してください。

ローカル開発では `./scripts/Start-Local.ps1` でビルド済みアプリを起動できます。このスクリプトは保存先をリポジトリ内の `artifacts/ScopePilot-data` に設定し、`.cache/dotnet` にSDKがある場合はそのランタイムを使用します。`-DataDirectory` で別の保存先も指定できます。このフォルダーは案件データを含むため、`artifacts` を整理するときは事前にバックアップしてください。

```powershell
$env:DOTNET_CLI_HOME = "$PWD\.dotnet-home"
Push-Location tools/playwright-runtime
npm ci
Pop-Location
dotnet build ScopePilot.csproj
dotnet run
```

GitHub Actionsでも同じ手順でPlaywright MCPランタイムを復元し、win-x64の自己完結型配布物を成果物として生成します。

配布ZIPは `powershell -ExecutionPolicy Bypass -File scripts/Publish.ps1` で生成します。自動テスト後、`artifacts` にWindows x64自己完結型ZIPとSHA-256ファイルを出力します。配布先での準備は [DISTRIBUTION.md](DISTRIBUTION.md) を参照してください。

配布インストーラーは `./scripts/Build-Installer.ps1` で生成します（Inno Setup 6.7.3以降が必要）。`-Runtime win-arm64` を指定するとWindows ARM64ネイティブ版を生成します。テスト、ZIP、Setup.exe、SHA-256を一括生成します。初回ガイドとPlaywright MCPを同梱し、外部ソフトは利用者が準備します。

主要ロジックの自動テストは `dotnet test Tests/ScopePilot.Tests.csproj -c Release` で実行できます。URL代表化、認証ロール、AI入力除外、実行差分、Burp連携、案件レポート、バックアップを検証します。

## Community EditionでのWeb探索に使用するMCP

- Playwright MCP本体はアプリに同梱され、インストール済みNode.jsから直接起動します。
- Burp: BApp StoreのMCP ServerをBurp Community Editionに追加し、MCPタブから有効化
- ScopePilotのセットアップにより、PlaywrightブラウザはBurp Proxy経由に設定されます。

外部サイトへの探索は、案件の許可範囲と禁止操作を確認してから実行してください。

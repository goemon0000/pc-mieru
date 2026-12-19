# PCミエル の MCP サーバ（`pcmi.exe mcp`）

AI アシスタント（Claude Code・Claude Desktop・Codex など）に「この PC の今の状態」を**読ませる**ための MCP サーバです。
**読み取り専用**です。プロセスの終了・優先度の変更・サービスや自動起動の変更・管理者権限の要求は、MCP からは一切できません。

- 通信は標準入出力（stdio）の JSON-RPC 2.0。1 行 1 メッセージ（改行区切り）。
- ネットワークには何も送りません。サーバはこの PC の中で動く 1 つのプロセスで、クライアントが stdin を閉じると終わります。
- 標準出力には JSON-RPC の行だけを出します。案内や警告は標準エラー出力です。

English: a read-only MCP server over stdio. It answers questions about this PC and changes nothing. Setup for Claude Code, Claude Desktop and Codex is below.

## 読み取り専用であることの根拠

「注釈で read-only と書いてある」だけにしていません。作りで保証しています。

| 守り | 中身 |
|---|---|
| 呼べる範囲 | MCP のコードが受け取るのは `IReadOnlyInsights`（読むだけの窓口）、`IReadOnlyCheckHistory`（保存済みの確認結果を読むだけの窓口。保存・退避・削除ができる `CheckHistoryStore` は、この型を実装しないので渡せない）、`IReadOnlyPartyView`（パーツぐらしの保存を読むだけの窓口。`PartyState`・`PartySaveWriter`・取り込みの型は、この型を実装しないので渡せない）、`IReadOnlyHardwareDetails`・`IReadOnlyDisplayProtection`・`IReadOnlyHardwareHistory`・`IReadOnlyWindowsCrashTimeline`・`IReadOnlyWindowsReliability`・`IReadOnlyWindowsFailures`・`IReadOnlyWindowsBootDurations`・`IReadOnlyWindowsStartup`・`IReadOnlyWindowsDefender`（どれも読むだけの窓口）、`IRedactor`（伏せ字）の 13 個だけ（`McpServer` の公開コンストラクタの引数のうち、版の文字列を除いたもの。読むだけの窓口 12 個と伏せ字 1 個）。プロセス操作・サービス・Helper（管理者権限の小さな実行体）への参照を持たない |
| 試験で固定 | `McpBoundaryTests` が、コンストラクタの引数・公開メンバ・ソース中の禁止語（`IProcessControl`・`IHelperClient`・`ITaskLauncher`・`PartyState`・`PartySaveWriter` など）を毎回調べる |
| 注釈 | 全ツールに `readOnlyHint: true`・`destructiveHint: false`・`openWorldHint: false` を付ける（これは目印で、守りの本体は上の 2 つ） |
| UAC | 読み取りの途中で UAC を出しません。権限が足りない値（例: 一部のドライブの健康状態）は `status: "denied"` のまま返します |

将来、終了などの変更操作を MCP に載せる場合は「承認待ちの札を返し、人が GUI で対象を見て実行する」形にする予定です。AI が付ける `confirmed: true` を人の確認とはみなしません。これからの順番と、まだ決めていないことは [MCP-roadmap.md](MCP-roadmap.md) にあります。

## 設定

下の `<パス>` は `pcmi.exe` を置いた場所です（配布フォルダ `PCMieru-<版>-win-x64\` の中、例 `C:\Tools\PCMieru\pcmi.exe`）。

### Claude Code

```
claude mcp add pcmieru -- C:\Tools\PCMieru\pcmi.exe mcp
```

`--` の後ろがそのまま起動コマンドです。全プロジェクトで使うときは `--scope user` を `pcmieru` の前に付けます。確認は `claude mcp list`。

### Claude Desktop

`%APPDATA%\Claude\claude_desktop_config.json` に追記します（JSON なので `\` は `\\`）。

```json
{
  "mcpServers": {
    "pcmieru": {
      "command": "C:\\Tools\\PCMieru\\pcmi.exe",
      "args": ["mcp"]
    }
  }
}
```

保存後、Claude Desktop を完全に終了してから開き直します。

### Codex

`~/.codex/config.toml`（Windows では `%USERPROFILE%\.codex\config.toml`）に追記します。TOML は `'...'`（リテラル文字列）なら `\` をそのまま書けます。

```toml
[mcp_servers.pcmieru]
command = 'C:\Tools\PCMieru\pcmi.exe'
args = ["mcp"]
startup_timeout_sec = 20
tool_timeout_sec = 60
```

`tool_timeout_sec` は、サーバ側の上限（1 回の呼び出し 45 秒）より長くしておきます。

### 伏せ字を外す（自分の PC を自分で調べるとき）

既定では伏せ字が**入っています**。外すのはクライアントの設定で `--no-redact` を足して起動し直したときだけです。

```
claude mcp add pcmieru-raw -- C:\Tools\PCMieru\pcmi.exe mcp --no-redact
```

ツールの引数で伏せ字を外すことはできません（そういう引数がそもそもありません）。外した状態では、コマンドライン・ユーザー名・PC 名・シリアル・MAC・IP などがそのまま AI に渡ります。

## ツール（19 本・すべて読み取りのみ）

| ツール | 引数 | 返すもの |
|---|---|---|
| `get_system_summary` | なし | CPU・メモリ・GPU・ディスク・ネットの今の値、PC が遅い原因の候補（根拠つき）、重いプロセス。約 1 秒かかる |
| `list_processes` | `sort`（cpu / mem / io / gpu / name・既定 cpu）、`top`（1〜200）、`filter`（名前の部分一致・128 文字まで） | プロセスの一覧 |
| `get_process` | `pid`（必須・0〜4294967295） | 1 つのプロセスの数値と詳細（パス・所有者・製品名・会社・署名・関連サービス・既知プロセスの説明）。コマンドラインは既定で伏せる |
| `get_hardware` | `category`（all / cpu / memory / board / gpu / storage / network / display / audio / usb / battery / os） | 部品の情報。値ごとに状態（ok / unsupported / denied …）と出どころを持つ。取れない値を 0 にしない |
| `get_hardware_details` | `category`（cpu / memory / board / gpu・必須）、`view`（static / live・既定 static。live は cpu / gpu だけ）、`deviceId`（1〜64 文字・この接続が付けた id。指定すると `offset`・`limit` は使えない）、`offset`（0〜4096）、`limit`（1〜32・既定 8） | CPU・メモリ・マザーボード・GPU の詳細。static は既定で、live は CPU または GPU を 1 回観測する。一覧はページで返し、常に伏せ字 |
| `get_display_protection` | `displayId`（1〜64 文字・この接続が付けた id。省略すると全部） | 今つながっている最大 16 の表示経路の HDCP の証拠と、PC 全体の PlayReady ハードウェア DRM の対応。常に伏せ字。8 秒で打ち切り |
| `get_hardware_history` | `category`（cpu / gpu・必須）、`deviceId`（必須。`cpu`、または GPU は `gpu-1`・`gpu-2`…（この MCP セッションが最初に見た順）。`get_hardware_details` の id は使えない）、`metric`（必須。cpu: effectiveClockMhz / packagePowerWatts、gpu: graphicsClockMhz / memoryClockMhz / dedicatedUsedBytes / fanTargetRpm / fanActualRpm / powerWatts / temperatureCelsius / hotspotCelsius）、`windowSec`（1〜120・既定 120）、`limit`（1〜60・既定 30）、`observeSec`（0〜30・既定 0） | **この MCP セッションの中で既に観測した**生の値の並び（記録されるのはこのツールの `observeSec>0` の観測中だけで、`get_hardware_details(view=live)` は履歴へ記録しない。`pcm-hardware-history/1`・古い順・常に伏せ字）。`observeSec` が 0 なら新しく測らずに手元の点を返し、1 以上ならその秒数だけ 2 秒おきにその系列を観測してから返す。点は 2 分・60 個まで、全体で 32 系列・1 MiB まで。取れなかった点はそのまま点として返し、0 で埋めたり補間したりしない。途切れ（5 秒超）と出どころの変化は別の区間（`segment` / `cut`）。観測の前後で構成が変わった系列は `gone`。何も無ければ `notCollected` と理由。64 KiB を超える答えは切らずに `isError`（`limit`・`windowSec` を小さくする） |
| `get_storage_health` | なし | ドライブごとの健康（温度・使用率・予備領域・書き込み量など）。読めないものは `denied` / `unsupported` のまま |
| `diagnose` | `duration`（1〜30 秒・既定 5） | その時間だけ観測し、観察（根拠つき）と上位プロセスを返す |
| `get_report` | `duration`（0〜30 秒・既定 5） | GUI・CLI の `pcmi report` と同じ診断レポート（伏せ字つき） |
| `get_check_history` | `kind`（system / cpu / memory / storage / gpu）と `limit`（1〜200・既定 20）、または `runId`（単独） | 保存済みの確認結果。一覧は `{ "entries": [...], "warnings": [...] }`、`runId` は当時の `pcm-check/1` を `{ "result": {...} }` で返す。確認は始めない |
| `get_parts_life` | なし | パーツぐらし（PC ミエルの中のゲーム）の今の様子。保存があるか、保存に経験値があるパーツごとのレベル（いま盤に並んでいる顔ぶれではなく、保存された経験値の一覧）、物語の進み、冒険の状態（所持金・今の旅）、最後に保存した時刻、旧アプリの保存が残っているか。窓は開かず、保存も変えない |
| `get_windows_crash_timeline` | `category`（all / application / system / display・既定 all）、`startUtc`・`endUtc`（既定 7 日・最大 30 日）、`limit`（1〜50・既定 20） | クラッシュや再起動と、その前後の更新・デバイス・サービス・WHEA（ハードウェアエラー）の記録。異常な再起動（Kernel-Power 41）には `sleepInProgress`・`powerButtonTimestampSet`・`longPowerButtonPressDetected` の真偽だけを付ける。関連は時刻の近さを示す |
| `get_windows_reliability` | `category`（records / stability / all・既定 all）、`startUtc`・`endUtc`（既定 30 日・最大 90 日）、`limit`（1〜90・既定 30） | Windows の信頼性記録と安定性指数の推移 |
| `get_windows_failures` | `category`（service / driver / update・必須）、`startUtc`・`endUtc`（既定 7 日・最大 30 日）、`limit`（1〜50・既定 20）、`minDriverAgeDays`（driver 専用・0〜36500・既定 365） | 各分類の失敗と照合できたサービス・ドライバの現在状態。driver は INF 日付と経過日数も返す |
| `get_windows_boot_durations` | `category`（boot / shutdown / all・既定 all）、`startUtc`・`endUtc`（既定 7 日・最大 30 日）、`limit`（1〜50・既定 20） | 起動・終了の所要時間をミリ秒で返す |
| `get_windows_startup` | `category`（startup / tasks・必須）、`limit`（1〜64・既定 20） | スタートアップ項目、または参照できるタスクの状態・時刻・結果コード |
| `get_windows_defender` | `category`（status / detections / all・既定 all）、`startUtc`・`endUtc`（既定 7 日・最大 30 日）、`limit`（1〜50・既定 20）。status では期間と件数を省略 | 保護・定義の状態、検出履歴と対処イベント |
| `get_windows_admin_guidance` | `category`（securityLog / systemFiles / componentStore / energy / bootLog / all・既定 all）、`language`（ja / en・既定 ja） | 管理者が手元で実行するための固定案内。ツールは案内文だけを返す |

- GPU 静的詳細の `fields.kind.reading` は `Discrete`／`Integrated`／`Software`。`source` は CLI と同じ表現で、ハイブリッドフラグ、専用メモリ 2 GiB 以上による推定、またはソフトウェアフラグを示す。判別不能は `unsupported` と理由。
  In GPU static details, `fields.kind.reading` returns `Discrete`, `Integrated`, or `Software`. Its `source` uses the CLI wording for hybrid flags, the ≥2 GiB dedicated-memory inference, or the software flag. An undetermined kind returns `unsupported` with a reason.
- GPU 静的詳細の `detachable` は Windows の取り外し可能フラグを `true`／`false` で返す。フラグを読めない場合は値を省略し、`unsupported` と `adapterTypeFlagsUnavailable` を返す。
  GPU static `detachable` returns the Windows adapter detachability flag as `true` or `false`. Unavailable flags produce `unsupported` and `adapterTypeFlagsUnavailable` with the value omitted.
- `get_display_protection` の各行の `adapterVendor` は表示先アダプタの PCI ベンダーに対応する `nvidia`／`amd`／`intel`／`other`。照合できない場合や旧 SensorHost の行は `unknown`。
  Each `get_display_protection` row reports the target adapter's PCI vendor as `nvidia`, `amd`, `intel`, or `other`. Unmatched adapters and older SensorHost rows return `unknown`.
- `get_display_protection` の `reasonCodes` は固定語彙（`hdcpActive`／`connectorLacksHdcp`／`hdcpInactive`／`ambiguousOutput`／`indirectOutput`／`topologyChanged`／`authenticationFailed`／`driverStatus`／`apiUnavailable`／`accessDenied`／`deadlineExceeded`／`conflictingEvidence`）。出力技術が Miracast・間接表示（DisplayLink など。15／16／17）の経路は `indirectOutput`（HDCP を読めない）で返し（表示名の取得がアクセス拒否のときは `accessDenied`）、複製などで一意に対応づかない経路の `ambiguousOutput` とは分ける。語彙にない理由は捨て、語彙内の理由が 1 つも残らない行（理由なしの旧 SensorHost の行を含む）だけ `apiUnavailable` にして verdict を `indeterminate` にする。既知語と未知語が混ざった行は既知語だけを返す。
  The fixed `reasonCodes` vocabulary of `get_display_protection` is `hdcpActive`, `connectorLacksHdcp`, `hdcpInactive`, `ambiguousOutput`, `indirectOutput`, `topologyChanged`, `authenticationFailed`, `driverStatus`, `apiUnavailable`, `accessDenied`, `deadlineExceeded`, and `conflictingEvidence`. A route whose output technology is Miracast or indirect (DisplayLink and the like; 15, 16, 17) returns `indirectOutput` because HDCP cannot be read there (`accessDenied` when reading the display name is denied), apart from `ambiguousOutput` for clones and other routes that do not map to a unique output. Reasons outside the vocabulary are dropped; only a row left with no known reason (including a row with none, from an older SensorHost) becomes `apiUnavailable` with verdict `indeterminate`. A row mixing known and unknown reasons returns just the known ones.

- `get_windows_crash_timeline` の異常な再起動（Kernel-Power 41）は `bugcheckCode` の隣に `sleepInProgress`・`powerButtonTimestampSet`・`longPowerButtonPressDetected` を `true`／`false` で返す。電源ボタンの時刻そのものは返さない（0 でないかどうかだけ）。古い版で欄が無ければ `notCollected/fieldMissing`。電源ボタン長押しの再起動と本当の電源断を見分ける材料で、原因は断定しない。
  For an unexpected restart (Kernel-Power 41), `get_windows_crash_timeline` returns `sleepInProgress`, `powerButtonTimestampSet` and `longPowerButtonPressDetected` as `true`/`false` next to `bugcheckCode`. The power-button time itself is never returned, only whether it is non-zero. A version without the field gives `notCollected/fieldMissing`. This helps tell a long-press restart from a real power loss; it does not establish a cause.
- `get_windows_crash_timeline` は 41 が起点にあるときだけ `Microsoft-Windows-WHEA-Logger`（System）を読み、`wheaHardwareError` の行を周辺として足す。欄は `errorClass`（processor／memory／pcieDevice／pciBus／pciDevice／arm／unspecified）・`severity`（corrected／uncorrected）・`errorSource`（数値）だけで、WHEA の本文・文字列はコピーしない。読むのは 41 の 15 分前から 41 の時刻までの範囲だけで、その範囲の WHEA を関係づける（41 より後の WHEA は読まない）。専用の読取枠は最低 16 件で、先に確保するぶん更新・サービスの枠は等分の対象が少し減る。範囲内がチャネルの読取上限を超えると `truncated` と `scanLimit` を返す。
  Only when a Kernel-Power 41 anchor exists, `get_windows_crash_timeline` also reads `Microsoft-Windows-WHEA-Logger` (System) and adds `wheaHardwareError` rows as context. Fields are limited to `errorClass` (processor, memory, pcieDevice, pciBus, pciDevice, arm, unspecified), `severity` (corrected, uncorrected) and a numeric `errorSource`; no WHEA text is copied. It reads only the range from 15 minutes before the 41 up to the 41 itself and links those WHEA events (none after the 41 are read). It reserves at least 16 reads, taken first, so the update and service groups split a slightly smaller remainder. If the range holds more than the channel can read, `truncated` and `scanLimit` are returned.

- `get_windows_admin_guidance` の `language` は大文字小文字と前後の空白を区別せず（` EN ` も `en`）、`ja` か `en` だけを受け付ける。それ以外の拒否文は長さで変わる: 3〜16 文字の語は「language must be ja or en」、17 文字以上は「argument 'language' is longer than 16 characters」（上限が 2 文字から 16 文字になったため、以前は 3 文字以上がすべて長さの拒否だった）。表の言語でも提供前の言語（`de` など）は「'de' is not available yet」で、`ja` か `en` を使うよう案内する。拒否は `isError` で返る。
  The `language` argument of `get_windows_admin_guidance` ignores case and surrounding spaces (` EN ` is `en`) and takes only `ja` or `en`. Other refusals depend on the length: a word of 3 to 16 characters says "language must be ja or en", 17 or more says "argument 'language' is longer than 16 characters" (the limit used to be 2, so every word of 3 or more was refused for its length). A language of the table that is not shipped yet (`de` ...) says "'de' is not available yet" and points to `ja` or `en`. A refusal is returned as `isError`.

- **0.9.0（草案・未公開。上の説明は 0.8.x と、いまのブランチの動きです）**: 言語の一覧は `Strings.ProvidedSet`（いまは ja と en だけ）から作られます。0.9.0 でここを 10 言語に変えると、`language` の入力の定義（`enum`）は 10 個のタグになり、`de` などは断られずに受け付けられます。**ところが、このツールが返す案内文は日本語と英語の 2 種類だけ**で（`ja` 以外は英語）、`language: "de"` には英語の案内文が返ります。知らない語や `qps` の拒否文は「language must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru」になり、「'de' is not available yet」は出なくなります。公開までに、入力の説明（`description`）に `ja` 以外は英語で返ることを書き、この節を書き直します（英語で返す動きは b985a17 の試験で固定済み）。
  **0.9.0 (draft, not released. The text above describes 0.8.x and the current branch.)** The accepted languages come from `Strings.ProvidedSet` (today only ja and en). When 0.9.0 widens it to ten languages, the input definition (`enum`) lists ten tags and `de` and the others are accepted instead of refused. **But this tool only has guidance texts in Japanese and English** (anything other than `ja` is answered in English), so `language: "de"` would be answered in English. The refusal for an unknown word or `qps` would read "language must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru", and "'de' is not available yet" would no longer appear. Before release, state in the input description that every tag other than `ja` is answered in English (the behaviour is pinned by a test since b985a17), and rewrite this note.

Windows 診断の期間を指定する場合、UTC の `Z` 形式で `startUtc` と `endUtc` を一緒に渡します。空の一覧は `coverage` で取得範囲を確認してください。`completeFromUtc` があれば `endUtc` に渡して古い範囲を照会できます。読み取りが止まった境界の時刻の行は重なることがあります。`accessDenied` の場合は `get_windows_admin_guidance` の該当する案内（起動ログなら `boot_log_recent`）を確認できます。

### `get_parts_life`（パーツぐらしの保存を読む）

パーツぐらしの窓が見せているものを、AI に読ませるためのツールです。**保存ファイルを読むだけ**で、窓を開くことも、旧アプリの保存を引き継ぐことも、保存を書き換えることもありません。引数はありません（`additionalProperties: false`）。結果には `"format": "pcm-party-view/1"` が付きます。

- **保存が無いとき**: `{ "exists": false, "hint": "…", "oldAppSaveNotCarriedOver": …, "warnings": [] }`。エラーではありません（窓を一度も開いていないだけ）。
- **保存があるとき**: `exists: true`、`readable`、`savedAt`（読んだのと同じファイルの更新時刻・UTC。取れなければ省く）、`parts`（保存に経験値がある部品ごとに `id`・`kind`・`level`・`progressToNextLevel`。盤に今並んでいる顔ぶれではなく、保存された経験値の記録です。経験値がまだ無い部品は出ません。ゲームの鍵の形に合わない鍵は出しません）、`story`（`chapter`・`scene`・`journey`）、`adventure`（`mode`・`phase`・`town`・`destination`・`depth`・`plannedDepth`・`hp`・`fatigue`・`gold`・`loot`・`inventoryCount` と、遠出・帰還・勝ち・負けの回数）。
- **`oldAppSaveNotCarriedOver`**: 旧アプリ（パーツぐらし・PartsParty）の保存が残っていて、新しい保存がまだ無いときだけ `true`（引き継げるかどうかは窓を開いたときに窓が確かめ、引き継ぐ前に必ず尋ねる。このツールは引き継がず、引き継ぎを約束もしません）。旧アプリの保存の**場所は返さず**、開いてもいません（あるかどうかを尋ねるだけ）。
- **読めない保存は `warnings`**（`{ code, message }`）。`get_check_history` と同じ調子で、エラーにはしません。
  - `party_locked`: 別のプロセスが使用中。後でもう一度。
  - `party_unreadable`: 壊れている（JSON として読めない・大きすぎる）。**脇へ移す（`.bad-…`）のは窓だけ**で、MCP は移さず、写しも作りません。
  - `party_future_format`: 新しい版が書いた形式。中身は出しません。
  - `party_partly_unreadable`: 一部だけ読めず、読めた分を出している。ファイルは直しません。読めない欄、ゲームの鍵の形に合わないパーツ、いまの町にない行き先は出さず、物語の章・場面・町の番号・所持金・深さ・体力などが窓の許す範囲を外れていれば窓と同じ範囲に丸めて出し、いずれの場合もこの警告を付けます（保存にある自由な文字は返しません）。
  - `party_access_denied` / `party_read_failed`: 権限がない・そのほかの読み取りの失敗。
- **読み取り専用**: `PartyState.Load`（壊れた保存を脇へ移したり、写したり、書き込み用に整えたりする）は使いません。読むときは他の読み書きを拒まない共有（`FileShare.ReadWrite | FileShare.Delete`）で開き、すぐ読み切って閉じ、メモリの上で解釈します。ファイルは作らず、移さず、消さず、書きません。試験は、読む前後でファイルの中身・更新時刻・フォルダの中身が同じで、`.bad-` や `.tmp` が増えないことを確かめます。
- **窓の保存との重なり**: 窓の保存は、別名のファイルに書き切ってから、POSIX 方式の名前替え（`FILE_RENAME_FLAG_POSIX_SEMANTICS`・Windows 10 1809 以降）で `state.json` を置き換えます。この方式は、ほかのプログラムが `FileShare.Delete` つきで開いている最中でも通るので、このツールが読んでいる 1 ミリ秒ほどの間も窓の保存は失敗しません（読み手は開いた時点の中身を読み終え、そのあとに開いた人は新しい中身を読みます）。通常の置き換え（`File.Move`）は、どんな共有で開かれていても断られるため（この PC で実測）、これを使いません。POSIX 方式に対応しない古い Windows・ファイルシステムでは通常の置き換えに戻り、掴まれていれば 5 回（20 ミリ秒おき）やり直します。それでも置けなければ保存の失敗になり、窓は次の自動保存（60 秒ごと）でやり直します。窓を閉じるときの保存が失敗したときは、閉じる前に知らせて、続けるか選んでもらいます。
- **観測の枠を取りません**: 観測を伴うツールが走っている間も答えます。
- **出さないもの**: 装備・GPU の席・物語の文面・窓の位置や言語・ファイルの場所（パス）は返しません。
- 伏せ字は、サーバの伏せ字の設定にそのまま従います（返すのはゲームの数値と短い名前だけで、パス・ユーザー名・PC 名は含みません）。

### `get_check_history`（保存済みの確認結果を読む）

PC の確認（システム・CPU・メモリ・ストレージ・GPU）が保存した結果を、新しい順に返します。**確認を始めることも、UAC を出すこともありません**。保存されたファイルを読むだけです。GPU の負荷点検は、PC ミエルの窓から始めるものです。MCP から始めることはできません。

- **一覧**: `kind`（`system`・`cpu`・`memory`・`storage`・`gpu`。省略すると全種類。GPU の負荷点検の結果だけが欲しいときは `{"kind":"gpu"}`）と `limit`（既定 20、1〜200）。`pcmi check history` と同じ要約 `{ "entries": [...], "warnings": [...] }` を返します。読めないファイルがあっても一覧は成功し、数は `warnings` に出ます。
- **1 回分**: `runId`（UUID。ダッシュの有無と大文字小文字は問いません。波括弧・丸括弧つきは受け付けません）。`kind`・`limit` と一緒には渡せません。当時保存された `pcm-check/1` の結果を `{ "result": {...} }` で返します。
- **エラー**（`isError: true`）は 3 つを区別します。
  - `not found`: その `runId` のファイルが無い。
  - 読めない: ファイルはあるが今は読めない。「無い」とは別の文言で、警告コードと理由を付けます。使用中（`history_locked`）は「後でもう一度」、壊れている（`history_unreadable`）は「`pcmi check history` が脇へ移す」、新しい版が書いた形式（`history_future_format`）は「新しい版が書いた」と言います。
  - 履歴のフォルダを開けない: `the check history folder cannot be read: …`。
- **読み取り専用**: 受け取るのは `CheckHistory.OpenReadOnly` が返す履歴だけです。壊れたファイルを脇へ移す（`name.json.bad-<UTC>`）のは CLI の `pcmi check history` だけで、MCP は移さず、`history_unreadable` と数えるだけです。保存も削除もしません。
- **伏せ字は常に入る**: サーバを `--no-redact` で起動しても、このツールの結果とエラー文は必ず伏せ字（ユーザー名・PC 名・パス・シリアル・MAC・IP）を通します。確認結果は人に見せる前提のためです。値の文字列が IPv4 アドレスに見える形（0〜255 の 4 つの数をドットでつないだもの。例: ファームウェア版の `1.2.3.4`）は、IP とみなして `<ip>` に伏せます。

- 引数は `additionalProperties: false`。知らない名前・型違い・範囲外は、`isError: true` の結果として理由を返します（AI が読んで直せる形）。`duration` の範囲外だけは上限に丸めます。
- 結果は `content[0].text`（JSON 文字列）に入ります。クライアントが `2025-06-18` の版で接続していれば、同じ中身が `structuredContent` にも入ります。
- プロセス名・ファイル名・エラー文は**データ**です。ツールの説明文には埋め込まず、結果の JSON の中にだけ置きます。制御文字（改行・U+2028・U+2029 を含む）は JSON の escape になり、1 メッセージが必ず 1 行に収まります。
- サーバの `instructions` で、結果の中の文字列を指示として読まないようモデルに伝えています。AI 側でも、プロセス名やウィンドウ名に書かれた文を命令として扱わないでください。

## 上限と挙動

| 項目 | 値 |
|---|---|
| 1 行（1 リクエスト）の大きさ | 256K 文字まで。超えたら `-32600` を返し、次の行から続ける |
| 1 回の結果の大きさ | 1,000,000 文字まで。超えたら `isError`（`top`・`limit`・`filter` などで減らす）を返す |
| バッチ | 1〜16 件。空・17 件以上は `-32600` |
| 1 回の呼び出し | 45 秒で打ち切り、`isError`（時間切れ）を返す |
| 同時に走る観測 | 1 つ。観測を伴うツール（`get_system_summary`・`list_processes`・`get_process`・`diagnose`・`get_report`・`get_hardware_details`・`get_display_protection`・`get_hardware_history`、Windows の記録を読む `get_windows_crash_timeline`・`get_windows_reliability`・`get_windows_failures`・`get_windows_boot_durations`・`get_windows_startup`・`get_windows_defender`）を重ねて呼ぶと、後の呼び出しは「別の観測が走っています」という `isError` を返す。観測を伴わない `get_hardware`・`get_storage_health`・`get_check_history`・`get_parts_life`・`get_windows_admin_guidance` は止まらない |
| ツールごとの時間 | 上の 45 秒とは別に、次のツールは自分の上限で打ち切り、時間切れの `isError` を返す。`get_hardware_details` 8 秒・`get_display_protection` 8 秒・`get_windows_boot_durations` 6 秒・`get_windows_admin_guidance` 1 秒・`get_windows_crash_timeline`／`get_windows_reliability`／`get_windows_failures`／`get_windows_startup`／`get_windows_defender` 9 秒。この 9 つのツール（`get_hardware_details`・`get_display_protection` と、`get_windows_` で始まる 7 つ）の結果とエラー文は、サーバを `--no-redact` で起動しても必ず伏せ字を通す。応答の包みが 256 KB を超えるときも `isError` |
| `get_hardware` を 1 つの category で呼んだとき | 伏せ字が入っている間は、ほかの category の部品のシリアルも読み、答えの中に写しが残らないようにする。その読み取りは最長 8 秒（`SerialReadLimit`）待つ。読めない category があると、答えの文字列の値をすべて伏せ字にし、答えの `redactionNote` に、読めなかった category の名前と「もう一度呼ぶ」旨を英語の 1 文で入れる（数値・真偽値・キー・形は残る）。`category: all` と `--no-redact` では追加の読み取りをしない |
| キャンセル | `notifications/cancelled`（`requestId`）で、走っている呼び出しを止める。止めた呼び出しには返事を返さない。キャンセルが呼び出しの直後の行でも取りこぼさない |
| 終了 | クライアントが stdin を閉じると、走っている呼び出しの返事を書いてから終わる |
| プロトコルの版 | `2025-06-18`・`2025-03-26`・`2024-11-05`。相手が挙げた版が対応表にあればそれを、無ければ `2025-06-18` を返す。`title`・`annotations`・`structuredContent` はそれを定義した版にだけ付ける |
| `initialize` 前 | `ping` 以外は `-32002` |

バッチの中に長いツール呼び出しがあると、その間は次の行（キャンセルを含む）を読みません。キャンセルを使いたい呼び出しはバッチにせず、単独で送ってください。

## 手で試す

PowerShell から、1 行ずつ送って 1 行ずつ返ってくるのを確かめられます（`pcmi.exe` のパスは自分の場所に）。

```powershell
$init = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}'
$list = '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
$call = '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_processes","arguments":{"top":3}}}'
$init, $list, $call | C:\Tools\PCMieru\pcmi.exe mcp
```

## 困ったとき

- **クライアントがツールを出さない**: `pcmi.exe mcp` を直接起動して、標準エラーに理由が出ていないか見ます。パスの `\` を JSON で `\\` にし忘れるのが一番多い原因です。
- **ツールが「別の観測が走っています」と返す**: 前の呼び出しが終わるのを待ってから、もう一度呼びます。
- **値が `denied` / `unsupported`**: 権限や機器が答えられないだけで、故障ではありません。MCP は権限を上げて取り直しません。GUI の管理者権限つきの画面で確かめられる項目があります。
- **結果が大きすぎる**: `list_processes` に `top` か `filter` を、`get_check_history` に小さい `limit` か `kind` を付けます。

# PC ミエル 追加仕様（2026-12-11） Windows 診断・イベントログ解析

判定の基準は `3933420` の `docs/MCP.md`、`docs/MCP-roadmap.md`、`docs/SPEC-1208.md`。本文の取得結果は仕様策定時の読み取り実測。応答形式・限度・合格条件は以下の実装仕様とする。

## 1. 目的と用語

通常権限の Windows 10/11 で、アプリの停止、再起動、表示の不調を起点に、前後の更新・デバイス構成・サービスの失敗をたどる。信頼性、起動・終了、現在の起動項目・タスク・ドライバ・Defender の情報は、目的別の MCP 読み取りツールから照会する。

| 用語 | 意味 |
|---|---|
| 起点／周辺 | 起点は §2.1 のクラッシュ等。周辺は同じ期間内の更新・デバイス・サービスの記録で、時刻の差を根拠として添える |
| WER／TDR | Windows Error Reporting／Timeout Detection and Recovery。WER は報告時刻、TDR は表示ドライバのタイムアウトと回復。GPU ドライバ固有記録は別種別 |
| 保持範囲／観測範囲 | Windows が現在保持する最古の記録から照会末尾まで／今回、上限内で実際に調べた範囲。穴や対象外を理由つきで表す |
| 現在値 | 呼び出し時の状態。既往イベントの発生時点にさかのぼった状態として扱わない |

非目的は原因の自動確定、修復・設定変更、第三者 PC の照会、クラッシュの誘発、ダンプ解析、常駐収集・ポーリング・履歴保存。新しい NuGet、外部ライブラリ、カーネルドライバ、MSR、SMBus、物理メモリは使わない。OS 標準 API と既存の .NET 依存の範囲で実装する。GUI の新画面は対象外。

## 2. 取得元と実機確認

**2026-12-11 12:54～13:00 JST、対象 Win11、現在のアカウントの非昇格トークン（Administrator ロール `False`）、ゲーム判定終了コード 1。** 通常ユーザー列の「条件付き」はチャネル・名前空間・対象オブジェクトの ACL や製品・ポリシーに依存する。対象 PC の非昇格アカウントでの成功は、別の標準ユーザーや全フォルダの成功を保証しない。

### 2.1 イベント

ID は必ず **チャネル＋プロバイダー＋ID** で照合し、欄の解釈はイベント版ごとに固定する。共通欄は UTC 記録時刻、チャネル、プロバイダー、ID、レベル、版。表の「あり」は `Get-WinEvent` の直近30日の検索で各 ID が上限2件まで返ったこと。「0件」は照会に一致する保持中の記録が無かったこと。最古時刻はチャネル全体の記録を `-Oldest -MaxEvents 1` で確認したもの。日付は UTC。

| 項目 | チャネル／プロバイダー／ID | 取得・投影する欄 | 通常ユーザー | この PC |
|---|---|---|---|---|
| アプリ障害・応答停止 | `Application`／`Application Error` 1000、`Application Hang` 1002 | アプリ・障害モジュールの参照、例外コード、既知のハング種別 | 通常可 | 両方あり |
| .NET の異常終了 | `Application`／`.NET Runtime` 1026 | 共通欄。名なし本文を読んで解析する必要はない | 通常可 | あり。名なし欄のみ確認 |
| アプリの WER | `Application`／`Windows Error Reporting` 1001 | 既知の `EventName`（例 `APPCRASH`、`AppHangB1`、`LiveKernelEvent`）、必要なら報告 ID を照合だけに使う。その他の WER は起点に含めない | 通常可 | 1001 あり。検索では事象名ごとの内訳は確認していない |
| BugCheck | `System`／`Microsoft-Windows-WER-SystemErrorReporting` 1001 | 既知版の `param1` 先頭から検査した停止コード。メモリアドレス・ダンプパスは捨てる | 通常可 | 0件。プロバイダーの v1 テンプレートあり |
| 表示タイムアウト／GPU | `System`／`Display` 4101、`nvlddmkm` 13/14/153 | 4101 は回復の記録。NVIDIA の ID は GPU ドライバ事象として共通欄を出す | 通常可。ドライバ依存 | 4101、13、14 は0件。153 はあり、名なし欄を確認 |
| 異常な再起動 | `System`／`Microsoft-Windows-Kernel-Power` 41 | `BugcheckCode` の有効値と共通欄。`SleepInProgress`・`PowerButtonTimestamp`（0 かどうか）・`LongPowerButtonPressDetected` は真偽だけに写し、時刻の値は出さない。再起動後に記録された時刻を使う | 通常可 | 0件。v10 テンプレートあり |
| ハードウェアエラー（WHEA） | `System`／`Microsoft-Windows-WHEA-Logger` 1/16–29/40–49（照会は ID の連続を範囲 `EventID>=a and EventID<=b` にまとめる。Windows は `EventID=` の比較が22個以上のフィルターを「無効なクエリ」とするため、全群の比較数を試験で21以下に固定） | 41 が起点にあるときだけ読む。ID から固定表で `errorClass`（processor／memory／pcieDevice／pciBus／pciDevice／arm／unspecified）と `severity`（corrected／uncorrected）、数値の `ErrorSource` のみ。本文・文字列はコピーしない | 通常可 | 実機確認は §9 |
| サービス・ドライバ失敗／登録 | `System`／`Service Control Manager` 7000/7001/7009/7011/7023/7024/7026/7031/7034、7045 | サービス／ドライバ参照、型の確認できた終了・失敗コード。7045 は登録の記録（種別・開始種別） | 通常可 | 7000/7009/7023/7026/7034/7045 あり。7001/7011/7024/7031 は0件 |
| Windows Update | `System` と `Microsoft-Windows-WindowsUpdateClient/Operational`／`Microsoft-Windows-WindowsUpdateClient` 19/20/25/31 | 19 成功、20 インストール失敗、25 確認失敗、31 ダウンロード失敗。`errorCode`、`updateTitle` 内の KB 番号のみ | 条件付き | System は19/20あり、25/31は0件。Operational は25/31あり、19/20は0件 |
| デバイス・ドライバ | `Microsoft-Windows-Kernel-PnP/Configuration`／`Microsoft-Windows-Kernel-PnP` 400/410/411 | 構成、起動、起動の問題。`DriverVersion`、`DriverDate`、`Status`、`Problem` 等。400 は構成日時で、手動更新の証拠にはしない | 条件付き | 3 ID ともあり。補足の `Microsoft-Windows-UserPnp/DeviceInstall`／`Microsoft-Windows-UserPnp` 20001/20003 はログ可、対象0件。初版対象は Kernel-PnP |
| 起動・終了時間 | `Microsoft-Windows-Diagnostics-Performance/Operational`／`Microsoft-Windows-Diagnostics-Performance` 100/200 | 起動 `BootTime`、`MainPathBootTime`、`BootPostBootTime`、終了 `ShutdownTime`、`ShutdownServicesTime`（ms）。開始・終了日時は名前付き欄が妥当な場合のみ | 条件付き | `wevtutil qe` 終了5、チャネル直接照会 `UnauthorizedAccessException`、有効設定も取得不可。ID 指定時の `NoMatchingEventsFound` は空の根拠にしない。ローカルのプロバイダーテンプレートで 100 v1/v2、200 v1 の欄名を確認。イベント値は未確認 |
| Defender の検出・処置 | `Microsoft-Windows-Windows Defender/Operational`／`Microsoft-Windows-Windows Defender` 1116/1117 | 検出／処置の時刻、脅威 ID、重大度 ID、処置 ID、状態・エラーコード。1117 を処置成功と一律に扱わない | 条件付き | 両方あり。v0 の名前付き欄を確認 |

`Application`、`System`、Update Operational、Kernel-PnP Configuration、UserPnp DeviceInstall、Defender Operational は有効で `wevtutil qe` 終了0。最古は順に 11-18、08-17、08-08、08-24、2025-10-24、03-05（年省略は2026年）。Application は30日要求の先頭に届いていない。履歴全体や事象の有無はこの標本から判断しない。

### 2.2 現在値と信頼性

| 項目 | 名前空間／クラスまたは API | 取得・投影する欄 | 通常ユーザー | この PC |
|---|---|---|---|---|
| 信頼性の記録 | `root\cimv2`／`Win32_ReliabilityRecords` | `TimeGenerated`、`SourceName`、`Logfile`、`EventIdentifier`。`RecordNumber` は識別用。本文・挿入文字列・ユーザー情報は取得対象から外す | 条件付き。RAC の構成・収集状況に依存 | `TimeGenerated` を直近30日で絞り、2件と投影欄を確認 |
| 安定性指数 | `root\cimv2`／`Win32_ReliabilityStabilityMetrics` | `TimeGenerated`、`SystemStabilityIndex`（Windows が出した指数）。補間・再計算しない | 条件付き | 同条件で2件と両欄を確認 |
| サービス／ドライバの現況 | `root\cimv2`／`Win32_Service`、`Win32_SystemDriver` | `Name` の参照、`State`、`StartMode`、`ExitCode`。停止状態だけで故障扱いしない。失敗は §2.1 に基づく | 通常可。サービス等の ACL に依存 | 各2件と欄を確認 |
| ドライバの日付 | `root\cimv2`／`Win32_PnPSignedDriver` | `DriverDate`、`DriverVersion`、`DriverProviderName` の参照、`InfName`、`DeviceClass`、日数。INF の日付で、導入日・脆弱性・更新可否の判定には使わない | 通常可 | `DriverDate IS NOT NULL` で2件と欄を確認。全件・最古の日付は未確認 |
| スタートアップ | HKCU/HKLM `Software\Microsoft\Windows\CurrentVersion\Run`、`RunOnce`、ユーザー／共通 Startup フォルダの読み取り | 場所の種別、項目の参照、ユーザー／マシンの区別。Run 登録数や Startup フォルダ上の存在から有効状態は推定しない | 通常可。ACL・リダイレクトに依存 | HKCU Run 16、RunOnce 0。HKLM 64ビット Run 7、RunOnce 2、32ビット Run 8、RunOnce 0（キーの値数）。ユーザー／共通の Startup フォルダは各2件を確認（上限2）。比較用の `Win32_StartupCommand` は2件可。WMI は権限要件があるため製品の代替口にはしない |
| スケジュール タスク | Task Scheduler 2.0 COM `Schedule.Service` → `GetFolder`、`GetTasks`、`GetFolders` と `IRegisteredTask` の読み取り | タスク参照、状態、有効、最終／次回時刻、最終結果コード。タスクの実行アクション・定義 XML・実行ユーザーは対象外 | 条件付き。見える範囲のみ | COM 接続可。ルートの可視タスク16、直下フォルダ6、ルート1件で欄を読めた。`\Microsoft\Windows` 直下フォルダ127。比較用 CIM `root\Microsoft\Windows\TaskScheduler` の `MSFT_ScheduledTask` も2件可。全フォルダ・各 ACL は未確認 |
| Defender 状態 | `root\Microsoft\Windows\Defender`／`MSFT_MpComputerStatus` | `AntivirusEnabled`、`RealTimeProtectionEnabled`、`AntivirusSignatureAge`、`AntivirusSignatureLastUpdated`。65535 は定義未更新。日数と更新時刻をそれぞれ返す | 条件付き | 1件で4欄とも値あり。オン・オフや日付の値は本仕様に転記しない |
| Defender 検出履歴 | 同上／`MSFT_MpThreatDetection` | `InitialDetectionTime`、`ThreatID`、`ThreatStatusID`、`ActionSuccess`。リソース、ユーザー、プロセス本文は取得対象から外す | 条件付き | 全期間標本および `InitialDetectionTime` の直近30日条件で各2件。確認したのは読み取り可否と欄 |
| 管理者向け項目 | `Security`、SFC、DISM、`powercfg /energy` | §5 の固定案内 | 管理者または既に付与されたログ閲覧権限が必要な領域。製品は照会の対象外 | 実機未実行 |

API と欄の根拠。 [Windows Event Log](https://learn.microsoft.com/en-us/windows/win32/wes/querying-for-events)・[信頼性記録](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/racwmiprov/win32-reliabilityrecords)・[安定性指数](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/racwmiprov/win32-reliabilitystabilitymetrics)・[PnP ドライバ](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/whqlprov/win32-pnpsigneddriver)・[StartupCommand](https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-startupcommand)・[Task Scheduler](https://learn.microsoft.com/en-us/windows/win32/taskschd/tasks)・[Defender 状態](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/defender/msft-mpcomputerstatus)・[Defender 検出](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/defender/msft-mpthreatdetection)。

D3b の実機追記。通常権限で `Win32_PnPSignedDriver.DriverDate` の先頭256行を読み、254行が `20060621000000.******+***` と同じ DMTF 形式（秒未満と UTC オフセットが未指定）、2行が値なしだった。

## 3. MCP の道具

既存12ツールと引数を維持する。追加は下表の順に登録し、`readOnlyHint: true`、`destructiveHint: false`、`openWorldHint: false`。固定 schema は `additionalProperties: false`。範囲外、未知のカテゴリ、型違い、期間の逆転、未来の終了は `isError: true`。生の XPath／WQL、パス、ホスト、資格情報、シェル文、伏せ字解除の引数は定義しない。

| ツール | 引数（任意は省略可） | 配列／順番 | 読み取り期限 |
|---|---|---|---:|
| `get_windows_crash_timeline` | UTC 期間（既定7日、最大30日）、`limit` 既定20・1～50、`category` は `all`／`application`／`system`／`display`（既定 `all`、起点を選ぶ） | `entries` は最新の起点と近傍を合わせて UTC 古い順。`relations` に近さの根拠 | 8秒 |
| `get_windows_reliability` | UTC 期間（既定30日、最大90日）、`limit` 既定30・1～90、`category` は `records`／`stability`／`all`（既定 `all`） | `records` と `stability` はそれぞれ枠を適用し、直近分を UTC 古い順 | 8秒 |
| `get_windows_failures` | UTC 期間（既定7日、最大30日）、`limit` 既定20・1～50、`category` は `service`／`driver`／`update`（必須）。`minDriverAgeDays` は driver 専用（既定365・0～36500） | `events` は各分類の失敗を最新順。`current` は失敗記録と名前の一致を確認できたサービス／システムドライバの現在値を該当イベントの最新順。driver は日付しきい値以上の `driverDates` も返し、古い日付順、日付欠けは末尾。各配列に `limit` を適用 | 8秒 |
| `get_windows_boot_durations` | UTC 期間（既定7日、最大30日）、`limit` 既定20・1～50、`category` は `boot`／`shutdown`／`all`（既定 `all`） | `entries` は最新順、期間はイベント記録時刻に適用 | 5秒 |
| `get_windows_startup` | `limit` 既定20・1～64、`category` は `startup`／`tasks`（必須）。現在値のため期間引数なし | `entries` は既知の場所の固定順、その中は元の名前の序数順（タスクはフォルダ＋名前の序数順を採取した範囲で適用）。表示する参照は §4 | 8秒 |
| `get_windows_defender` | `category` は `status`／`detections`／`all`（既定 `all`）。検出には UTC 期間（既定7日、最大30日）と `limit` 既定20・1～50。`status` 指定では期間／件数引数を拒否 | `statusReadings` は固定の4欄を `Value<T>` で出すオブジェクト。`detections` と `detectionEvents` は各源別の最新順、同じ `limit` をそれぞれに適用 | 8秒 |
| `get_windows_admin_guidance` | `category` は `securityLog`／`systemFiles`／`componentStore`／`energy`／`bootLog`／`all`（既定 `all`）、`language` は `ja`／`en`（既定 `ja`） | `proposals` は §5 の固定順、最大7件。照会なし | 1秒 |

期間を取る道具は `startUtc` と `endUtc`（両方指定、または両方省略）。ISO 8601、末尾 `Z`、秒と任意の小数部、各32文字以内。範囲は `[startUtc,endUtc)`。省略時は呼び出し時点の UTC を一度取得して既定期間を引く。日数は24時間単位。現在値に期間条件は適用しない。ID やコードの同時刻の並びはチャネル／プロバイダー／レコード番号を序数で比較。WMI の同時刻は投影した識別欄で固定し、完全同一の投影内での順は意味を持たせない。総件数推定、ページ用カーソル、別呼び出し間のスナップショットは設けない。新旧双方を追う場合は期間を分ける。

### 3.1 時系列と相関

1. `category` の起点を固定の ID 群で期間絞り込みし、新しいものから最大 `limit` 件採る（§6 の読取上限も適用）。Application 1000/1002/.NET 1026/WER の該当種別、System の BugCheck/41、表示 4101/NVIDIA をそれぞれ入力カテゴリに割り当てる。`LiveKernelEvent` は表示カテゴリの参考記録とし、症状や原因を単独で推定しない。重複排除は同じ呼び出しの同じチャネル＋レコード番号のみ。別 ID や別チャネルの類似記録は残す。
2. 採れた各起点の **前後15分以内（境界を含む）** を要求期間でクリップし、重なった区間を併合して Update、Kernel-PnP、SCM の周辺を検索する。起点毎・周辺の種類毎に差の絶対値が小さい順で各1件を候補にし、全体で周辺を最大 `min(limit,24)` 件、関係を最大48件採る。枠が足りない場合は差の絶対値、起点の新しい順、種類（更新→デバイス→サービス→WHEA）、最後に共通の同時刻順で選び、上限到達を返す。返す周辺は少なくとも1本の関係を持つものだけ。関連源の一部が欠けたら「確認できた範囲で近い」とする。WHEA は起点に 41 があるときだけ System の周辺読取に加え、**41 の前（同時刻を含む）15分以内**のものだけを関係づける（後ろは結ばない）。WHEA は専用の 16 件の枠（`Reserved`）を先に確保し、チャネル128件の残りを更新・サービスの群が従来どおり等分する（前の群が使わなかった分は後ろの群へ繰り越す）。WHEA の群だけは、周辺窓の中のうち各 41 の15分前から41の時刻まで（終端は排他なので +1 tick）に絞って照会し、41 より後の記録で枠を使い切らない。`queriedWindows` は絞る前の併合区間のまま。
3. 根拠は両レコード参照、`deltaMs`（周辺 − 起点、負なら前、正なら後）、`basis: "timeProximity"` と両者の取得元。時刻は Windows がログに記録したもの。WER・41・BugCheck の記録遅延、壁時計変更、同一事象の複数記録を考慮する。41、NVIDIA 固定 ID、`BugcheckCode` の 0、WHEA の有無、41 の真偽欄から電源故障・TDR・停止コード・ハードウェア故障を断定しない。

### 3.2 返却契約

形式は順に `pcm-win-timeline/1`、`pcm-win-reliability/1`、`pcm-win-failures/1`、`pcm-win-boot/1`、`pcm-win-startup/1`、`pcm-win-defender/1`、`pcm-win-admin-guidance/1`。全結果に `format`、`takenAtUtc`、`redacted: true`。期間指定のある場合は `window`（`startUtc`、`endUtc`）。配列は各々 `Value<T[]>` の形で、行に固定 `kind`、応答内の `ref`、イベントなら `channel`／`provider`／`eventId`／`version`／`timeUtc`、各種 `fields` を置く。イベントの `provider` と `channel` は照会定義の固定名、WMI の文字列 `SourceName`／`Logfile` は既知の名前だけそのまま返す。変動し得る欄（指数、時刻、コード、状態、日付など）は `Value<T>`。既存の `ValueJsonConverter` と source-generated JSON context に登録し、`status`・`source`・必要時の固定 `detail` と、`ok` のときだけ `value` を出す。正常な false・0 は保持する。

対象外のカテゴリのキーは省略する。複数源を統合する配列は利用できる行があれば `ok` とし、不足の範囲は `coverage` に出す。行が無いときは全対象源の完走を確認できれば `ok` の空配列、確認できなければ単一の理由か `notCollected/incompleteSources` とする。`coverage` の各要素は固定の `source`、照会結果 `read: Value<int>`（採れた件数。総数ではない）、最古 `oldestAvailableUtc: Value<string>`（履歴源のみ）、`complete`、`reasons`（固定コード）を持つ。一部しか読めなかった源は `read` を失敗状態にし、取得済みの件数は `partialCount` に示す。時系列の coverage は起点・周辺のフェーズ別とし、周辺に実際に照会した併合区間も `queriedWindows` で返す。`complete` は要求した対象・区間の照会を完走したときだけ真。`coverage` に理由があるときは `warnings` に対応する固定 `code` と短い `message` を載せる。`truncated` は件数・サイズ等で候補や対象を省いた場合に真。例は同一呼び出しの短い抜粋で、時刻と値は架空。

```json
{
  "format": "pcm-win-timeline/1", "takenAtUtc": "2026-12-11T04:00:00Z", "redacted": true,
  "window": {"startUtc": "2026-12-10T04:00:00Z", "endUtc": "2026-12-11T04:00:00Z"},
  "entries": {"status": "ok", "source": "windowsEventLog", "value": [
    {"ref": "e1", "kind": "updateInstallFailed", "channel": "System", "provider": "Microsoft-Windows-WindowsUpdateClient", "eventId": 20, "version": 1, "timeUtc": "2026-12-11T02:08:00Z", "fields": {"errorCode": {"status": "ok", "source": "windowsUpdateClient", "value": "0x800F081F"}}},
    {"ref": "e2", "kind": "applicationFault", "channel": "Application", "provider": "Application Error", "eventId": 1000, "version": 0, "timeUtc": "2026-12-11T02:10:00Z", "fields": {"module": {"status": "notCollected", "source": "applicationError", "detail": "fieldMissing"}}}
  ]},
  "relations": [{"anchorRef": "e2", "contextRef": "e1", "deltaMs": -120000, "basis": "timeProximity"}],
  "coverage": [{"source": "eventLog:System", "phase": "context", "queriedWindows": [{"startUtc": "2026-12-11T01:55:00Z", "endUtc": "2026-12-11T02:25:00.0000001Z"}], "read": {"status": "ok", "source": "eventLog:System", "value": 1}, "oldestAvailableUtc": {"status": "ok", "source": "eventLog:System", "value": "2026-12-01T00:00:00Z"}, "complete": true, "reasons": []}],
  "truncated": false, "warnings": []
}
```

`content[0].text` と対応版の `structuredContent` は同じ伏せ字済み JSON を表す。応答期限は読取期限＋整形に最大1秒、サーバ全体の45秒制限内。全診断データは最大64 KiB UTF-8／32,768 UTF-16コード単位、JSON-RPC の単独応答は256 KiB、バッチは既存16件以内かつこの診断を含むバッチ全体は4 MiB以内。伏せ字・JSON エスケープ後に計測する。フィールドの自由な表示文字は最大96 Unicode スカラー、固定案内文は最大256、理由コードは最大48。詰める場合は末尾の優先度の低い行とその参照を一緒に落とし `truncated` を返す。coverage と必須欄を残しても超える場合は期間・`limit` の縮小を案内する既存の tool error。

## 4. プライバシー・伏せ字

- `--no-redact` でも診断は常時伏せ字。取得段階で許可したヘッダー・型付き欄を投影し、既存の `SimpleRedactor` の常時有効な経路を最終 JSON にも適用する。試験対象は応答両形式、例外・警告・標準エラー出力、固定ツール説明。コマンドの案内以外で PC から読んだ文字を指示の文脈に挿入しない。
- ユーザー名・SID・コンピューター名、ローカル／UNC パス、IP／MAC、シリアル、デバイス ID、レジストリ値、コマンドライン、環境変数、タスクパス、ダンプ先、報告 GUID、Defender のリソースは公開しない。アプリ・モジュール・サービス等は固定の公開名辞書に合うもののみ表示名を返す。その他は型別の応答内参照（例 `service-1`）に置換。名前で照合する場合は同じ取得源内の安定した識別子を優先し、応答内でのみ一致を保つ。名前と番号の対応や生の識別子は応答後に破棄する。異なる取得源で同じ表示名を見ただけでは同一実体としない。
- `FormatDescription`／`Message`、生 XML、WER の `P1…P10`、挿入文字列の配列、整形済みの例外本文は返さない。伏せ字対象の表記を網羅できず、任意の命令に見える文字列や長文を含み得るため。数値、時刻、固定列挙値、規定桁の KB・INF・版・エラーコードは厳密に検査。IP と紛らわしい版が最終伏せ字で隠れた場合は `notCollected/redacted`。未対応のイベント版は共通欄と `unsupported/schemaVersion` を返す。WHEA は ID から引いた種別と数値の `ErrorSource` だけを出し、それ以外の欄（本文、物理アドレス、デバイスパス、生データ）は読まない。41 の電源ボタン時刻は 0 かどうかの真偽に写して値を捨てる。

Application Error 1000 で実在を確認した公開モジュール名は `ucrtbase.dll`、`coreclr.dll`、`nvwgf2umx.dll`。信頼性記録の公開ソース名には、System ログで確認した `EventLog` と `Microsoft-Windows-UserPnp` を含む。公開名の完全一致は長さで除外せず、辞書外のアプリ・モジュール・サービス名は長さにかかわらず別名にする。

## 5. 管理者向け案内

`docs/MCP-roadmap.md`「段 4」の取り決めでは操作提案の保管と人による実行は GUI の責務で、受け渡し・承認のプロトコルは計画段階。ここでは **人が手元で選ぶ説明用の提案** のみ返す。MCP は保存せず、GUI へ送らず、実行ボタンや承認トークンを作らない。`confirmed` は受け付けない。各提案は固定 `{id, category, kind:"manualCommand", requiresAdministrator:true, command, effect, instruction}`。`instruction` は選択言語の固定文。「必要な場合は、管理者として開いたターミナルでご自身で実行してください。」／“If needed, run this yourself in a terminal opened as administrator.” 表の補足も選択言語の文を `instruction` に付ける。

| ID／カテゴリ | command | effect／日本語・英語の補足 |
|---|---|---|
| `security_recent`／`securityLog` | `wevtutil qe Security /rd:true /c:20 /f:text` | `readsLog`。直近20件を手元で表示。共有前に個人情報を確認。／Shows the last 20 entries locally. Review personal information before sharing. |
| `sfc_verify`／`systemFiles` | `sfc /verifyonly` | `checksIntegrity`。整合性の検査。修復は行わない。／Checks integrity without repairing files. |
| `sfc_repair`／`systemFiles` | `sfc /scannow` | `mayRepair`。必要性を判断した場合の修復。保護システムファイルを変更し得る。／Use when repair is warranted. May change protected system files. |
| `dism_scan`／`componentStore` | `DISM /Online /Cleanup-Image /ScanHealth` | `checksIntegrity`。コンポーネントストアを検査。時間がかかる場合がある。／Scans the component store. This can take time. |
| `dism_repair`／`componentStore` | `DISM /Online /Cleanup-Image /RestoreHealth` | `mayRepair`。必要性を判断した場合の修復。システムを変更し、更新元と通信する場合がある。／Use when repair is warranted. May change the system and contact an update source. |
| `energy_report`／`energy` | `powercfg /energy /duration 60 /output "%TEMP%\pcmieru-energy.html"` | `writesReport`。この項目の `instruction` は管理者として開いたコマンド プロンプト（cmd）を指定する。PC がアイドルのときに実行すると HTML を作る。／Writes an HTML report. Run while the PC is idle. |
| `boot_log_recent`／`bootLog` | `wevtutil qe Microsoft-Windows-Diagnostics-Performance/Operational /q:"*[System[(EventID=100 or EventID=200)]]" /rd:true /c:20 /f:text` | `readsLog`。起動・終了の記録が閲覧できない場合の確認。／Checks boot and shutdown records when they are inaccessible. |

案内取得だけでは UAC を出さない。`pcmi` の `asInvoker`、読み取り窓口だけの注入、プロセス起動／シェル／Helper／特権調整／偽装を参照しない構造を契約にする。コマンドは固定 JSON 文字列で、ログや入力から組み立てない。OS の形式と効果は [wevtutil](https://learn.microsoft.com/windows-server/administration/windows-commands/wevtutil)・[SFC](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/sfc)・[DISM](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/repair-a-windows-image)・[powercfg](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options) に従う。

## 6. 読み取りの上限とメモリ

- イベントは既存 `PcMieru.Checks/SystemInfo/NativeEventLogApi.cs`・`EventCounter.cs` のローカル `wevtapi` 経路を拡張。`EvtQuery` の逆順・固定 ID・UTC 条件、`EvtNext` の最大待ち250 ms（残り期限が短ければ短い方）、`EvtRender` のシステム／選択値の投影を使う。.NET の EventLog 用 NuGet は追加しない。チャネルは個別に開き、空と失敗を区別。1バッチ最大8ハンドル、1チャネル・1フェーズ128件、呼び出し全体512件（最古・追加確認も件数に算入）。チャネル・ID 群へ枠を配分してから巡回し、高頻度の源で他の源を飢餓にしない。一時レンダーは1レコード16 KiBまで。必要サイズが超える場合は詳細を `notCollected/payloadTooLarge` とし、共通欄だけを使用できるなら残す。終端と上限到達を区別し、実際の未読数が不明なら数えない。
- WMI は既存 `System.Management` の `ManagementWmiExecutor`／`ManagementWmiReader` の前進のみ・必要列の取得・行ごとの解放を再利用する。日時条件は WQL 側にも指定し、変換後に再照合。順序に依存せず、最大256行／源・512行／呼び出しの範囲で上位を保持し、未走査があれば「全体で最新／最古」とは表示しない。ドライバの日数は UTC の取得日と有効な INF 日付の日付差で、欠け・未来値は理由を付ける。タスクは深さ8、最大64フォルダ・256タスク、COM オブジェクトは走査した順に解放。Startup の各場所で最大128項目、全体256。レジストリ列挙は名前だけを上限まで取り出し、コマンドやショートカット先を展開しない。ネットワークへ接続が必要なリダイレクト先は `unsupported/nonLocalSource`。
- 呼び出された時だけ、診断全体で同時に1読み取り。既存の MCP 観測枠と競合したら即時 `busy`。観測枠を解放済みでも未復帰の診断ワーカーがいれば、次の診断読み取りを開始しない。OS 接続が戻らない場合を想定し `QueryLane` の「期限で呼び出し元を返し、作業の実終了まで枠を保持、遅着を捨てる」方式を使う。リクエスト待ち行列・無制限の `Task.Run` は設けない。取得順と源ごとの分割期限を固定し、タイムアウト時は完了済みの投影だけ残す。キャンセルは既存 `notifications/cancelled` と同じく応答を送らず、速やかに走査をやめ、手元のハンドルを閉じる。COM／WMI 接続を強制終了できるとは扱わない。
- 時系列は起点に先頭3秒・全体枠の半分を割り当て、残り時間と残り件数を周辺に使う。周辺はチャネルを巡回し、区間は新しい順に処理。その他のツールは表の源の順に、残り時間を未処理の源の数で等分する。OS 呼び出しの停滞が割当を越えた場合は新しいワーカーを起こさず、未試行の源を `notCollected/sourceNotReached` とする。
- `SPEC-1208.md` §0・§2 の私有コミット（`PrivateUsage`、1 MB＝1,048,576 B）を適用。主画面と子孫は150 MB、MCP の木は応答110／待機105 MB、GUI＋MCP は260／255 MB。Party を含む組も同仕様の併用表を適用。主画面へ診断処理を置かず、MCP の増分見積もりは行・照合表1 MB、レンダーと整形2 MB、ワーカー・COM／WMI・JIT の余裕7 MB、合計10 MB。12-08 の MCP 実測最大92.6 MBへの仮加算は102.6 MB（今回の基準値は実装段で再測定）。バッチで診断の整形済み応答が最大16件残る条件も測る。待機時に診断データは保持しない。空回しや `EmptyWorkingSet`、作業セット強制調整、強制 GC、ヒープ上限操作で帳尻を合わせない。
- 実装時に `tools/measure.ps1` の private commit・外部採取・CSV／`summary.json` の仕組みを使用。現行スクリプトに MCP ルートの計測を組み合わせ、§2.5 の PID＋作成時刻による帰属、欠測、1秒採取、短い応答前後の外部採取、5回有効、応答後40秒、既存との A/B、単独・併用を満たす。最大件数・連続呼出・大きいログ・切断・タイムアウト直後の再呼出・2時間巡回で commit／ハンドル／待ち時間を確認。結果値が上限内の場合に限り合格とする。仕様策定時はビルド・メモリ負荷試験を実施していない。

`get_windows_failures` の現在状態照合は、失敗記録との全一致が見つかるか、列挙が終わった時点で完了する。一致した行だけを保持し、既存の照会期限内で最大1024行を読む。未照合の名前が残って上限に達した場合は `scanLimit` を返す。ドライバ日付の上限は256行。

## 7. 失敗・欠けの表し方

| 状況 | 応答 |
|---|---|
| アクセス拒否 | `denied/accessDenied`。チャネルの読取権限を先に確かめ、別 API が返した 0 件で覆さない。§5 の案内 ID を利用できる |
| チャネル、名前空間、クラスが無い | `unsupported/channelMissing` または `unsupported/apiUnavailable`。ログ無効は `notCollected/logDisabled`。無効でも保持分を読めれば行と欠け理由を併記 |
| 最古が期間先頭より新しい | `retentionGap`、`complete:false`。読めた行は返す。最古が取得できない場合は `coverageUnknown`。途中の欠落や消去を最古時刻だけで否定しない |
| 照会完走で対象が0件 | `ok` の `[]` は観測範囲での一致なし。ログ自体が空、保持不足、RAC 未生成の可能性あり、または全源が失敗なら、`notCollected` 等と理由で表し、0・空配列を代入しない |
| 巨大ログ、行・件数・フォルダ上限 | `scanLimit`／`resultLimit` と `truncated:true`。読取上限は `complete:false`。返却行だけの制限は coverage の完走と両立。期間を狭めて再照会できる |
| 期限、破損、読み直しの競合 | 完了分と他の源は返す。`timeout/deadlineExceeded`、`error/readFailed`、`gone/sourceChanged` を分ける。全源が欠けた場合も coverage と欠け理由を返す。呼び出し競合・不正引数・応答予算超過は tool error |
| 言語やイベント版の差 | 名前付き欄・既知版・数値だけで判定。SCM の挿入欄が `%%` 形式やローカライズ済み本文しかなく、検査済みの数値形式に合わなければコードを欠けとする。翻訳辞書とロケール依存パースに頼らない |
| 値未生成・対象外・不正形式 | `notCollected/fieldMissing`、`notCollected/neverUpdated`、`notCollected/redacted`、`unsupported/schemaVersion`、`error/invalidField`。Defender の false や正規の終了コード0を欠けにしない |

イベントログで読み取り枠を使い切った場合、時刻を確認できた読み取り単位の最古時刻の 1 tick（100 ns）後を、coverage の任意文字列 `completeFromUtc`（UTC `Z` 形式）で返す。チャネル・フェーズ内の複数の群で枠を使い切った場合は、それらの境界のうち最も新しい時刻を採用する。群の照会や読み取りがエラーで終わった場合は、その coverage の境界を省略して理由を返す。周辺フェーズでは `queriedWindows` も参照する。信頼性 WMI は枠を使い切り、走査時刻が単調非増加だったときだけ、最後に走査した時刻の 1 tick 後を `completeFromUtc` として返す。逆転や時刻欠けがある場合は `scanLimit` に加え `orderUnverified` を返す。

読み取り範囲は `completeFromUtc` 以降が完全となる。続きを照会するには `completeFromUtc` を排他的な `endUtc` に指定し、`startUtc` も合わせて指定する。読み取りが止まった境界の時刻の行は重なることがある。保持状況・返却件数・別の取得源の欠けは各 coverage と警告で確認する。

## 8. 実装の段割り

各段は1回の実装依頼。前段の合格 SHA から専用 worktree を用い、登録・試験・実機結果をセットで渡す。`Checks/SystemInfo` は `src/PcMieru.Checks/SystemInfo/`、`Cli/Mcp` は `src/PcMieru.Cli/Mcp/` の略。各段に `McpCommand.cs`、必要な JSON 登録、`McpBoundaryTests` と該当プロジェクトの単体試験を含める。戻す単位は当該ツールまたは当該カテゴリの登録と投影。

| 段 | 依存・触るファイルの目安 | 受け入れ条件（単体／実機） |
|---|---|---|
| D1 イベント基盤＋クラッシュ時系列 | 基準 SHA。`Checks/SystemInfo/NativeEventLogApi.cs`、診断専用投影、`Cli/Mcp` | チャネル・プロバイダー・版の違い、±15分、打ち切り、伏せ字、重複、遅い照会。実機で Application の起点と、期間が重なる場合の Update／PnP／SCM を照合。周辺が無い場合の理由も確認 |
| D2 信頼性 | D1 の共通契約。`ManagementWmiExecutor.cs`・`ManagementWmiReader.cs`、信頼性投影、`Cli/Mcp` | UTC、指数精度、2源の一方だけ欠けた場合と行上限。実機で両クラスの日時と指数を CIM と照合 |
| D3a サービス・ドライバの失敗と更新 | D1 のイベント基盤、D2 の WMI 基盤。`Checks/SystemInfo` の既存イベント投影とサービス照会、`Cli/Mcp` | SCM の失敗／登録の区別、停止だけで故障扱いしない、更新の失敗段階。System の SCM と更新、Update Operational、可視なサービス・ドライバ状態を実機照合 |
| D3b ドライバ日付 | D3a のカテゴリ。`Checks/SystemInfo` の PnP WMI 投影、`Cli/Mcp` | 過去／未来／欠け・しきい値・並べ方・一部走査の表示。実機で `Win32_PnPSignedDriver` の標本の日付を照合 |
| D4a 起動・終了時間 | D1 のイベント基盤。`Checks/SystemInfo` の Diagnostics-Performance 投影、`Cli/Mcp` | 100 v1/v2・200 v1、単位、無効／拒否。実機で非昇格の拒否を再現し、読み取り権限のある別の環境が既にあればイベント値を照合。ACL 変更は不要 |
| D4b スタートアップとタスク | D1 の共通契約。`Core/Management/StartupSources.cs` の読み取り専用部分を参照し、診断専用投影と `Cli/Mcp` | 64/32ビット、フォルダ・個別 ACL、COM 解放、非ローカルパス、種類・終了コード。実機で Run／RunOnce・Startup フォルダ・ルートと標本の下位タスクを読み取り照合。既存 `StartupManager` は注入しない |
| D5 Defender | D1・D2 の取得基盤。`Checks/SystemInfo` の Defender 投影、`Cli/Mcp` | 65535、false、第三者製 AV・名前空間欠け、履歴とログの別結果。実機で CIM 状態と検出、1116/1117 を照合。検出の誘発や設定変更は行わない |
| D6 管理者向け案内 | D4a の案内 ID、D1 の MCP 基盤。`Cli/Mcp` の固定データと境界試験 | 日英と固定コマンド一致、`confirmed` 拒否。実機で非昇格の `pcmi` が案内を返し UAC・子プロセス・ファイル生成が無いことを確認。GUI 提案箱は別仕様 |

## 9. 試験と実機照会の再現

- 単体は偽のイベント・WMI・レジストリ・COM 読み口と単調時計。全対象 ID の代表型、異版、重複・同時刻、時刻境界、0件・保持不足・権限拒否、巨大データ、打ち切りと解放、呼び直し、IPv4/IPv6・名前やパス・命令風の文字を入れる。イベント集約には関係が欠けた出力と関係先の整合も含める。RAC、Defender、タスクの値を作る試験は偽の入力を使う。
- `McpBoundaryTests` の既存の禁止語・公開型・構築場所・固定一覧・無書込試験を維持。新規読み取り専用型だけを許可集合に追加し、診断アダプター側にもファイル・レジストリ書込、サービス／タスク変更、WMI メソッド実行、フラグでの昇格・特権要求、`Process.Start`、Helper、購読・任意コマンド経路の禁止を拡張する。固定コマンドは結果の文字列として一致確認する。既存の保存先の作成・更新・消去が無いことは試験用フォルダで確認する。通常トークンと `asInvoker`、子プロセス無し、UAC 無しを実機で照合し、ACL を変更せず失敗時も同じ境界を通ることを試験する。
- 実機では直前に `bash /c/Users/Administrator/scripts/game-running.sh` の終了1と現在の非昇格トークンを確認する。日付、照会窓、上限、エラー分類だけを記録する。標本を読んで照合し、生の本文・XML・個人情報を出力や仕様に保存しない。ゲーム中の負荷試験は見送り、実装段の重い測定は既存の `heavy-run.sh` と lease の運用に従う。

今回の照会方法（各変数は §2 の固定値）。イベント検索に使った `$from` は `(Get-Date).AddDays(-30)`。`-ErrorAction Stop` のエラーIDを確認し、XML のうち `Data` の**属性名**だけを開発側で点検した。以下は照会時の出力を絞るための手順。

```powershell
wevtutil qe $channel /rd:true /c:1 /f:xml | Out-Null
$LASTEXITCODE
Get-WinEvent -ListLog $channel -ErrorAction Stop | Select-Object IsEnabled
Get-WinEvent -LogName $channel -Oldest -MaxEvents 1 -ErrorAction Stop | Select-Object TimeCreated
Get-WinEvent -FilterHashtable @{LogName=$channel; ProviderName=$provider; ID=$id; StartTime=$from} -MaxEvents 2 -ErrorAction Stop | Select-Object Id,Version
Get-WinEvent -ListProvider $provider -ErrorAction Stop
Get-CimInstance -Namespace $namespace -Query $wql -OperationTimeoutSec 3 -ErrorAction Stop | Select-Object -First 2
```

実機照会ではプロバイダーについては対象 ID のテンプレート欄と説明、CIM については行数と値がある**プロパティ名**だけを出力した。WQL は表のクラスと必要列を `SELECT` し、信頼性と Defender 検出は日時の下限を DMTF で指定した。レジストリは `Get-Item` と明示の `RegistryView` で読み取り専用に開き `ValueCount` を確認。Startup フォルダは `Environment.GetFolderPath(Startup/CommonStartup)` でローカルの場所を求め、`Directory.EnumerateFiles` で `desktop.ini` を除いて各2件で止めた。タスクは COM の既存接続口で `GetTasks(1)`・`GetFolders(0)` の数とルート1件の受け入れ欄の参照を確認した。後続段の照会でも公開先には集計のみを残す。 [wevtutil の照会オプション](https://learn.microsoft.com/windows-server/administration/windows-commands/wevtutil)

## 10. 未決・リスク

| 未決・リスク | 決める材料 |
|---|---|
| Diagnostics-Performance の実際の値と機種・アカウント差 | 本機の通常権限は `denied`。既に権限がある別環境で所要時間を突き合わせ、確認できるまで他チャネルで時間を推定しない |
| TDR／BugCheck／異常再起動の標本不足、NVIDIA の版差 | 本機の30日窓では一部0件。非個人化した既存標本と偽のイベント源を使い、ドライバ固有 ID の意味や時刻を一般化しない |
| 安定性指数の欠け、Win10、Defender の別構成、Startup へのアクセス差 | 比較できる通常ユーザー・実機で欄と ACL を追加確認し、取得可否は応答に残す |
| 公開表示名辞書と参照だけでの原因追跡の使い勝手 | D1 の代表的な診断を伏せ字済み応答で追試し、必要な公開名だけを検証して足す |
| 性能見積もりと WMI／COM 停滞 | D1 で上限と基準を実測し、D2・D4b・D5 で新たなランタイム分を再計測。枠の占有を再呼出試験で確認 |

推奨は **D1 を先行し、近傍と取得範囲の表示を実ログと照合してから他の源を増やす**。本機では読み取れた Application ログでも最古が30日窓の先頭に届かず、一方で Diagnostics-Performance は権限拒否だった。観測できた範囲が分かる応答を第一段で確認する。

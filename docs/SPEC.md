# PCミエル（PC Mieru）仕様書 v0.2

Windows のタスクマネージャーより軽く・見やすく・CLI と AI からも使える、プロセス管理と PC 部品の詳細表示のアプリ。
web-autoai.com が配布する（GitHub Releases・サイトに紹介ページ）。MIT。

- 2026-11-08 v0.1。Codex 相談 r1（技術選定・範囲・安全、`docs/review/codex-r1.md`）を反映。
- 2026-11-08 v0.2。Codex 点検 r2（`docs/review/codex-r2.md`）を反映。**r2 の §1 と §3 の API・安全の注意（構造体のオフセット、PDH のインスタンス解析、StartupApproved の値、EcoQoS の 2 操作、WinVerifyTrust の設定、IsProcessCritical/PPL の判定、NVMe の 128bit、EDID の辿り方 等）は、この仕様の一部として守る。** この本文と食い違うときは本文を正とし、本文に無い細部は r2 に従う。
- 方針の一言: **「取れない物を取れたと言わない」**。各値は取得元と状態を持ち、欠損を 0 や「正常」に置き換えない。
- 軽さの主張は実測だけ（§11）。測る前に「タスクマネージャーより軽い」と書かない。

## 1. 対象と前提

- Windows 10 22H2 / Windows 11、x64。日本語 UI を先、英語を次。
- 通常の利用者権限で起動する（asInvoker）。管理者が要る操作は補助 exe（§8）に閉じ込め、その都度 UAC。見るだけでは昇格しない。唯一の例外が、利用者が自分で入れる任意の「ネットワークメーター」（§4.1・§8。UAC 1 回、読み取り専用）。
- **自前のカーネルドライバは配らない。** WinRing0 も使わない。ファン・クロック・電圧の制御はしない。
- 計測・レポート・MCP・点検は通信しない。外へ出る通信は **更新の確認だけ**で、GitHub（`api.github.com` と `github.com` の Release）に https で行く。設定が「通知」か「自動」のときだけで、「オフ」と未選択では通信しない。送るのは `User-Agent: PCMieru/<版>` と `Accept` だけ。詳細は `docs/REDACTION.md` の「通信するもの（更新の確認）」。もう 1 つ、利用者がアドレスと番号を入れて「つなぐ」を押した間だけ、同じ LAN の中の「USB で起動した PC」と通信する（インターネットへは出ない。`docs/SPEC-USB-TOOLS.md` §6）。
- 対象の利用者: 初心者（「何が重いのか知りたい」）〜上級者（列を足して詳細を見る・CLI・AI）。

## 2. 構成

```
PCMieru.exe            GUI（WinForms・GUI サブシステム・通常権限）。AssemblyName=PCMieru
pcmi.exe               CLI と MCP サーバ（`pcmi mcp`。コンソール サブシステム）。AssemblyName=pcmi
PCMieru.Party.exe      パーツぐらし（WPF・net10.0-windows・asInvoker）。AssemblyName=PCMieru.Party
PCMieru.Helper.exe     管理者の要る型付きの操作だけ。NativeAOT の単体 exe（隣の DLL に依存しない）。1 回の UAC で 1 要求
PCMieru.NetMeter.exe   プロセスごとのネット送受信量だけ（任意・§4.1）。管理者で動く常駐の読み取り専用 exe。NativeAOT の単体 exe。Wire だけを参照
PCMieru.Swap.exe       インストール先のファイルの入れ替えと巻き戻しだけ。NativeAOT の単体 exe・asInvoker。通信のコードには届かない（発行時に検査）
PCMieru.SensorHost.exe ハングし得るメーカー API（NVML・ADLX）の隔離。stdout に JSON 行。AssemblyName=PCMieru.SensorHost
PCMieru.gate.txt       起動の門のファイル（インストール先の直下・名前と中身が固定）。配布物の検証がハッシュを確かめ、更新の状態の識別子もこれから作る
PcMieru.Core.dll       UI に依存しない計測・部品情報・操作・レポート・データの形
PcMieru.Update.dll     更新の確認（フィード）・pcm-bundle/1 の manifest と検証・入れ替えの取引（journal）
PcMieru.Party.Core.dll パーツぐらしの規則の層（物語・装備・セーブの形・盤の射影・取り込み）。WPF を参照しない
```

- **Windows のファイル名は大文字小文字を区別しない。** `PCMieru.exe` と `pcmieru.exe` は同じ名前になるので、CLI は `pcmi.exe`。
- .NET 10、WinForms＋通常 JIT。ReadyToRun で起動を速くする。トリミング・NativeAOT は GUI/CLI/SensorHost/Party では使わない（WinForms・WPF は非対応）。NativeAOT は Helper・ネットワークメーター・Swap の 3 つの exe だけ（Helper とネットワークメーターは管理者で動く。Swap は asInvoker）（パーツぐらしの PartsLife.Check と同じ形。発行時に「exe の隣を探す読み込み」が無いことを検査）。
- 配布は自己完結（self-contained）のフォルダを ZIP 1 本に。GUI・CLI・SensorHost は同じランタイムを共有する（利用者に .NET の導入を求めない）。発行は各 exe を別フォルダに publish → 1 つに集める。同名のファイルは中身（sha256）が一致することを確かめ、不一致なら発行を止める（黙って上書きしない）。
- GUI と CLI と MCP は **Core の同じ Snapshot だけ** を使う。計算を別々に持たない。
- 再利用元: パーツぐらし（goemon0000/parts-life、同じ持ち主・MIT）の NVML・ADLX・GPU アダプタ・PDH・NVMe/SMART 解析。写した物はファイル頭に出典を書く。

## 3. データの形（Core）

```
Snapshot {
  schemaVersion: "1",
  takenAtUtc, intervalMs,
  system: { cpu, memory, disks[], nics[], gpus[], uptimeSec, disksState, nicsState, gpusState },
  processes: ProcessInfo[]
}
Value<T> = { value?: T, status: "ok"|"unsupported"|"denied"|"timeout"|"error"|"gone"|"notCollected", source: string, detail?: string }
```

- 一覧（`disks`・`nics`・`gpus`）は状態を持てないので、横に `disksState`・`nicsState`・`gpusState`（`Value<int>`）が付く。読めたときは ok と件数、読めなかったときはその status と理由。**空の一覧は、状態が ok のときだけ「無い」と読む。** GUI と CLI は、状態が ok でない空の一覧を空の枠にせず、その文を出す。状態が未設定（古い JSON・手で組んだ Snapshot）の一覧は何も言わない。
- プロセスの識別は **PID＋作成時刻**（`ProcessKey`、JSON では文字列 `"<pid>:<createTime FILETIME 10進>"`）。PID だけで操作しない。
- JSON のキーは英語で固定。単位はキー名に入れる（`workingSetBytes`、`cpuPercent`）。2^53 を超え得る値（FILETIME、128bit の NVMe カウンタ、累積の転送量）は 10 進の文字列。それ以外は number。
- 時刻は UTC の ISO 8601（表示用）。操作のキーは ISO から作り直さない。
- Snapshot は観測区間（開始・終了）を持つ。初回・復帰直後・カウンタの逆行は CPU% を `notCollected`。
- メモリの列の意味（r2 §1）: `privateWorkingSetBytes`＝WorkingSetPrivateSize、`workingSetBytes`＝WorkingSetSize、`commitBytes`＝PrivatePageCount（バイト数そのもの・ページサイズを掛けない）。PagefileUsage は使わない。

## 4. 計測（軽さの要）

| 物 | 取り方 | 頻度 |
|---|---|---|
| 全プロセス | `NtQuerySystemInformation(SystemProcessInformation)` 1 回＋前回との差分（CPU 時間・I/O 転送量）。バッファ不足は広げて再試行 | 間隔ごと |
| プロセスのパス・説明・発行元・アイコン・コマンドライン・所有者 | 選択時か表示時に遅延取得してキャッシュ（ProcessKey ごと）。毎秒全部を開かない | 初回だけ |
| 署名の確認 | 詳細を開いたときだけ（WinVerifyTrust） | 選択時 |
| CPU 全体・コアごと | `NtQuerySystemInformation(SystemProcessorPerformanceInformation)`、processor group を考慮 | 間隔ごと |
| メモリ | `GlobalMemoryStatusEx`＋`GetPerformanceInfo`（コミット・キャッシュ・ページプール） | 間隔ごと |
| ディスク | PDH `PhysicalDisk`（`PdhAddEnglishCounter`＝日本語 Windows の名前問題を避ける）。クエリは保持 | 間隔ごと |
| NIC | `GetIfTable2`（送受信の差分）＋`GetAdaptersAddresses` | 間隔ごと |
| GPU 全体・プロセス別 | PDH `GPU Engine`（エンジン種別ごとに合算し、代表値は最も忙しいエンジン＝タスクマネージャーと同じ考え）・`GPU Process Memory`／`GPU Adapter Memory` | 間隔ごと（GPU 列・タブを見ていない間は止める） |
| GPU 温度・電力・ファン・クロック | SensorHost（NVML／ADLX）。ハングしたら SensorHost を殺して作り直す | 2 秒 |

- 既定の間隔 1 秒。選べる: 0.5／1／2／5 秒・一時停止。最小化中は 5 秒、トレイ表示もしない（v1）。
- プロセス一覧は `ListView` の VirtualMode。行は差分更新、グラフは自前の軽い描画（ダブルバッファ）。
- 並べ替え中も、選択中・右クリック中は行を動かさない。
- 列名は「I/O 読み取り」「I/O 書き込み」（B/s）。プロセスの読み書き量（ファイル・ネットワーク・デバイスの合計）であり、物理ディスクの転送量ではない。画面のヒントでもそう書く。タスクマネージャーの「ディスク」列の代わりとは称さない。
- CPU % = `100 × Δ(UserTime＋KernelTime) / Stopwatch の実経過 / 有効な論理 CPU 数`。全体の CPU は KernelTime から IdleTime を引く。タスクマネージャーと「同じ」とは書かず、式をヘルプに書く。
- processor group: 論理 CPU 64 超の機械では group ごとに取る（取れなければ取れた分だけ・欠けを status で示す）。
- GPU: エンジンの識別は `(adapter LUID, phys, eng)`。同じエンジンの PID 分を合計し、代表値は最も忙しいエンジン。プロセスの代表値もそのプロセスの最も忙しいエンジン。PDH のインスタンス名 `pid_…_luid_…_phys_…_eng_…_engtype_…` はトークンとして解析し、知らない形は欠損に。

### 4.1 プロセスごとのネット送受信量（任意・ネットワークメーター）

プロセスごとの送受信量は ETW でしか取れず、ETW のリアルタイムセッションは管理者を要する。だから **利用者が自分で入れたときだけ**、管理者で動く別 exe `PCMieru.NetMeter.exe` が計測し、通常権限の GUI・CLI に累積値を渡す。見るだけでは昇格しない。既定はオフ。

- **出力**: `ProcessInfo` の `netSendBytesPerSec`・`netReceiveBytesPerSec`（B/s、`Value<double>`、source は `etw:Microsoft-Windows-Kernel-Network`）。メーターが動いていない間は、全プロセスの値が理由を持つ。Off／Starting＝`notCollected`、Declined（UAC を断った）＝`denied`、Failed（起動後に壊れた）＝`error`（理由つき）、Unsupported（Fakes・CI）＝`unsupported`。Running のときだけ実値。
- **取得元**: ETW の Microsoft-Windows-Kernel-Network（`{7DD42A49-5329-4832-8DFD-43D979153A88}`、キーワード IPv4＝0x10・IPv6＝0x20）。数えるイベント（Windows 11 build 26300 で実測）は TCP 送信／受信が IPv4＝10／11・IPv6＝26／27、UDP 送信／受信が IPv4＝42／43・IPv6＝58／59。ペイロードの `PID` と `size`（UInt32）を使い、**ヘッダの PID は使わない**（ペイロードの PID と違う）。イベント 18（TCP の copy）は 11 と二重なので数えない。イベントの形は tdh で確かめ、予想と違う物は数えず「読めなかった数」に足す。
- **起動（オプトイン）**: `INetMeterControl.StartAsync()` が ShellExecute の `runas` でメーターを起動する（UAC 1 回）。呼び出し元が既に昇格しているときは普通の起動。UAC を断れば Declined。メーターは `PCMieru.exe` と同じフォルダの物だけを起動する（探さない）。
- **引数**: `--parent <pid> --parent-created <FILETIME> --pipe PCMieru.NetMeter.<16〜64 桁の 16 進> --user-sid <SID>` の 4 つを各 1 回だけ。厳格に解析し、形の違う物・足りない物・余る物は終了コード 2（SID は SDDL に入るので、正規の SID の形以外は拒む）。親の pid と作成時刻が実在の親と一致しなければ終了コード 3 で、ETW もパイプも開かない。
- **セッション**: 実時間のセッションを 1 本だけ、名前は `PCMieru.NetMeter.<利用者の SID>`、ミリ秒のフラッシュ（`EVENT_TRACE_USE_MS_FLUSH_TIMER`、FlushTimer **100 ミリ秒**）、時刻は生の QPC（`ClientContext=1` と `PROCESS_TRACE_MODE_RAW_TIMESTAMP`。下の「バイトの時刻」）。起動と同時に開始する（接続を待たない）。メーターを強制終了するとセッションは残る（実測）。同名のセッションが残っていたら**その名前だけ**を止めて 1 回だけやり直す（引き継ぎ）。他のセッションには触らない。ディスクには何も書かない。
- **パイプ**: 名前付きパイプ・非同期・インスタンスは 1 つ・first-instance・リモートのクライアントは拒否・DACL は `D:P(A;;GRGW;;;<利用者の SID>)`（利用者本人だけ）。接続してきたクライアントの pid と作成時刻が `--parent` と一致しなければ切る。呼び出し側も、パイプのサーバの pid が自分が起動したメーターの pid か確かめ、違えば**何も送らない**（Stop も）。読むときは Identification の偽装レベル（偽のサーバに権限を貸さない）。
- **通信（版 1）**: 要求は 8 バイト（長さ 4＋版 2＋種別 1＋予約 1）。種別は Read と Stop だけ。応答は長さ（u32）＋44 バイトのヘッダ（タイムスタンプ・失ったイベント数・失ったバッファ数・読めなかったイベント数・セッションの健全さ・エラーコード）＋項目 28 バイト（pid u32・作成時刻 FILETIME i64・送信の累積 u64・受信の累積 u64）×最大 16384。大きさ・版・予約・件数が合わない物は推測せず捨てる。
- **終了**: メーターは、親の終了・クライアントが切れて 5 秒戻らない・起動後 30 秒誰も接続しない・Stop・Ctrl+C／閉じる／ログオフ／シャットダウンのどれかで、**必ず ETW セッションを止めてから**終わる（親が殺されても親のハンドルを待っているので終わる）。応答の書き込みは 10 秒で諦める。終了コード: 0 正常・1 DLL の探索設定に失敗・2 引数・3 親が違う・4 パイプ・5 内部。メーターはディスクへの書き込み・通信・コマンドの実行をしない。呼び出し側の `Stop()` は待たず、`Dispose()` は 3 秒まで待つ。
- **何を数えるか**: TCP と UDP、IPv4 と IPv6、送信と受信のデータのバイト数。**ループバックは送り手の送信と受け手の受信の両方に出る**（同じプロセス内なら 1 回ずつ。実測: 4 MiB を同じプロセスの中で送ると、送信も受信もちょうど 4,194,304）。PID 4（System）も他と同じプロセスとして出す。メーターが開けなかったプロセス（イベントの届く前に終了・PID 0）の分は「終了したプロセスの分」の合計に入れ、**他のプロセスには渡さない**。
- **NIC の合計とは一致しない**: NIC（§4）の送受信は物理や仮想アダプタのフレームの量で、こちらはプロセスのデータの量。ループバック・VPN の外側の包み・オフロード・ヘッダ・再送・TCP/UDP 以外（ICMP など）で差が出る。「NIC の内訳」「一致する」とは書かない。ヘルプにもそう書く。
- **識別**: (pid, 作成時刻 FILETIME)。メーターは初めて見たときにプロセスを開いたままにし（その間 PID は別のプロセスに再利用されない）、そのハンドルから作成時刻を読む。この値が `ProcessKey` と一致する（実機で確認）。終了したプロセスの項目は落とす。項目は最大 16384 で、超えたら終了済みから落とす。
- **バイトの時刻（ETW はまとめて渡す）**: ETW は、イベントが起きてから約 1〜3 回のフラッシュ後にまとめてコールバックへ渡す（Windows 11 build 26300・32 論理プロセッサで実測: フラッシュ 250 ミリ秒で 276〜777 ミリ秒、100 ミリ秒で 107〜324 ミリ秒、50 ミリ秒で 61〜185 ミリ秒。バッファをまたいで時刻順に並べるため）。**配達の時刻でバイトに刻むと、読みごとに入るイベントの時間幅がまちまちになり**、totals が正しくても秒ごとの値が振れる（実測: 4.00 MB/s の一定の送信が 0.00 2.23 4.60 3.96 1.80 6.38 MB/s に見えた）。だから**バイトにはイベント自身の時刻を刻む**:
  - 時刻は `EVENT_RECORD.EventHeader.TimeStamp`（`PROCESS_TRACE_MODE_RAW_TIMESTAMP` で生の QPC のまま）を、メーターの時計 `MeterClock`（QPC を 100 ns に直す、同じ式）に換算した値。イベントの時刻と「今」が同じ基準なので引き算できる（実測: イベントの時刻は常に今以前で、遅れは上の範囲。生の QPC が取れないときの代わりは FILETIME から開始時に取る差で換算する案だったが、実機で取れたので使っていない）。
  - 応答のタイムスタンプは**地平線 H**: 読んだ時刻 − **Lag（750 ミリ秒）**を 100 ミリ秒の区切りに切り下げた値。後戻りしない。累積は「H より前のイベントのすべてで、後のものを含まない」。H より新しいイベントはプロセスごとの 100 ミリ秒のバケット（最大 32 個）に待たせ、H が過ぎたところで累積に足す。すると 2 回の読みの差を H の差で割った値は、**配達のまとまりがどうであっても**その窓（前の H から今の H）のイベントだけの値になる（入りも出も正確）。
  - **Lag の選び方**: H より前のイベントがすべて配達済みであること。実測の最大 324 ミリ秒（フラッシュ 100 ミリ秒）の 2 倍以上の 750 ミリ秒にした。フラッシュを 250 ミリ秒にすると最大が 777 ミリ秒で Lag 750 を超え、1 秒（既定）なら比から 3 秒余りと見込まれ、Lag が長くなりすぎる。フラッシュを短くする代償はコンシューマとロガーの起こされる回数だけで、通信が無ければバッファは空で何も渡らない（オプトインの管理者プロセスなので許す）。`NetMeterEvents.FlushTimerMilliseconds`（100）と `NetMeterCounters.LagTicks`（750 ミリ秒）の比は単体試験で守る（Lag は 6 回のフラッシュ以上）。
  - **遅れたイベント**: 地平線がすでに過ぎた時刻のイベントが届いたら（Lag が配達の遅れより短い）、その場で累積に足す（総量は正確なまま、入る窓が次の窓になるだけ）。数えて `NetMeterCounters.LateEvents` に出す（通信の形式には出さない・診断用）。増えるなら Lag が短い。
  - 時計より先の時刻（別の基準の時刻）は今として扱う。誰も読まないときも、プロセスごとのバケットは 32 個まで（超えたら最古を累積へ畳み、地平線を進める）。静かな通信では、地平線が時計に従って進むので、B/s は直前の値を繰り返さず 0 に減る。**B/s の経過時間はこの H の差で計算し、フロントエンドの時計は使わない。**
- **B/s の規則**（`NetRateCalculator`）:
  - 最初の読み・Stop/Start の後の最初の読み（世代が変わった）・時計の逆行は基準にするだけで `notCollected`（0 にしない）。
  - 前回の読みにいなかったプロセスは `notCollected`（新しいプロセスで窓の全部を覆わない）。両方の読みにいて項目が無ければ、通信が無かったので `ok` の 0（測った 0）。
  - カウンタが後戻りしたら `notCollected`。
  - その窓で失ったイベント・バッファ、読めなかったイベントがあれば、全プロセスを `error`（個数つき）にする。下限値を測定値として出さない。
  - **取得間隔が 100 ミリ秒より短いと、2 回の読みが同じタイムスタンプ（同じ区切り）になる。そのときは経過 0 秒で割らず 0 にもせず、直前の窓の B/s を繰り返し、detail に「前の値と同じ（メーターに新しいカウンタがまだ無い）」旨を残す。**直前の窓にいなかったプロセスは `notCollected`。（以前はまとまりが 1 秒ごとだったのでアプリの 0.5 秒の間隔で起きていたが、今は区切りが 100 ミリ秒なので、ほぼ起きない。）
- **壊れ方**: 1 回のタイムアウト・切断では捨てず、1 回だけ再接続する。Failed の理由は、セッションの拒否・ETW の資源不足・セッションが外から止められた・パイプの喪失・応答なし・不正な応答・他者のパイプ・メーターの終了、のどれかを detail に出す。自分のフォルダに exe が無いときは Unsupported（理由つき）、自分の利用者 SID や作成時刻が読めない・起動できないときは Failed。
- **配布**: `PCMieru.NetMeter.exe` は Wire だけを参照する NativeAOT の単体 exe（NuGet なし・P/Invoke だけ・manifest は `asInvoker`）。発行スクリプトが Helper と同じ検査（DependentLoadFlags に 0x800・静的 import が System32 の DLL だけ・大きさの上限）をかけ、引数なしで起動して終了コード 2 を確かめる。tdh.dll は遅延で読む（静的 import に出ない）ことを csproj の検査が保証する。開発ビルドでは、アプリとテストの隣に管理された（非 AOT の）メーターが置かれる。
- **未確認**（`docs/ADMIN.md` に書く）: UAC のプロンプトを通る起動（開発 PC のシェルは昇格済みで、普通の起動の経路だけ実機で確かめた）・別資格情報の UAC（メーターは別の利用者で動く）・Win10・メーターが動いたままの OS のスリープ復帰。

## 5. 画面（GUI）

左に縦のナビ、右に中身。上に検索とメニュー（表示・間隔・テーマ・言語・常に手前）。

1. **概要**（起動時の画面・初心者向け）: CPU／メモリ／GPU／ディスク／ネットワークのカード（今の値・小さなグラフ・温度があれば温度。ネットワークは送受信の合計で、書き方は下の「ネットワークの単位」に従う）。その下に「いま重いアプリ」上位 5（製品名で）。「気づいたこと」欄（§6 の観察）。
2. **プロセス**: ツリー表示／一覧表示の切替。既定の列＝名前（製品名）・CPU・メモリ（プライベート作業セット）・ディスク・ネットワーク・GPU・状態（応答なし＝窓が `IsHungAppWindow`／中断＝全スレッドが Suspended）。列の追加＝PID・I/O の読み／書き・ネットワークの送信／受信（合計の列を送りと受けに分けたもの）・exe 名・ユーザー・優先度・スレッド・ハンドル・作業セット・コミット・起動時刻・コマンドライン・セッション・アーキテクチャ・効率モード。群の分け方は**独自の基準**（見える窓を持つ＝アプリ／Windows のフォルダの署名済み＝Windows／それ以外＝バックグラウンド）をヘルプに書き、タスクマネージャーと一致するとは称さない。
   上部に「新しいタスクを実行」（ShellExecute。管理者で、のチェックは Helper ではなく `runas` 動詞）。
   サービスを持つプロセス（svchost 等）は詳細ペインにサービス名を出し、サービスタブへ移れる（逆も）。
   プロセスごとの通信量（GUI 側）: 「ネットワーク」列は送信と受信の合計（Core の `NetSendBytesPerSec`／`NetReceiveBytesPerSec`、単位は B/s）。既定で表示（ディスクと GPU の間）、棒つき、並べ替えは降順が先で、生の値の合計で比べ、欠損は昇順でも降順でも最後。値が無い間は灰色の「-」を出し、セルの説明に理由（まだ計測していない／準備中／管理者の確認で許可されなかった／失敗／この PC では計測できない）を書く。列の見出しと「表示する列」の項目の説明に「TCP と UDP を、ループバックや VPN も含むすべてのアダプターで数えるので、パフォーマンスのアダプターごとの値とは合わないことがある」と書く。「送信」「受信」の列は既定で隠し、「表示する列」から出せる。すでに列を保存してある人には、ネットワーク列を 1 回だけ足す（`proc.cols.v`）。その後に隠せば隠れたまま。
   計測は任意で、管理者の確認が 1 回出る（Core の `INetMeterControl`）。上部のボタン「通信量を計測」（盾つき）は Off／拒否／失敗のときに押せる。準備中は押せず「計測を準備中…」。計測中は「計測を止める」（盾なし）。この PC で計測できない（Unsupported）ときはボタンごと隠す（無効のボタンには説明が出ないため）。開始は UI スレッドの外で呼び、状態の変化は UI スレッドに戻して表示する。設定「起動時に通信量の計測を始める（管理者の確認が出ます）」（`net.meter.autostart`、既定オフ）をオンにすると、起動のたびに 1 回だけ開始する。
   右の詳細ペイン: アイコン・製品名・説明・発行元・署名・パス・親・起動時刻・コマンドライン（折り畳み）・送信／受信（今の速さ。列と同じ単位と、値が無いときの扱い）・「これは何？」（§6 の既知の説明があれば）・操作ボタン。
   操作（右クリックと詳細ペイン）: 閉じる（窓があるときだけ。HWND→PID/ProcessKey を照合して `SendMessageTimeout(WM_CLOSE)`）・終了（TerminateProcess、確認あり）・ツリーごと終了（その時点の子孫の ProcessKey を全部確保し対象件数を出して確認・部分成功を出す）・優先度（realtime は出さない）・効率モード（`SetProcessInformation(ProcessPowerThrottling)` の EXECUTION_SPEED を Control/State 両方＋`IDLE_PRIORITY_CLASS`。変更前の優先度と mask を覚え、解除で戻す。Win10 では「EcoQoS」と書かず「低 QoS」）・CPU の割り当て（v1 は単一 group 内の hard affinity だけ）・ファイルの場所を開く・プロパティ・Web で検索（既定のブラウザ。プロセス名だけを渡す）・情報をコピー。
3. **パフォーマンス**: CPU（全体／コアごと切替・クロック・コア数・キャッシュ）・メモリ（使用・コミット・キャッシュ・スロット使用数・速度）・各ディスク（使用率・読み書き速度・応答時間）・各 NIC（送受信。縦軸・見出し・統計は「ネットワークの単位」に従い、リンク速度だけは常に bit）・各 GPU（エンジン別・専用／共有メモリ・温度・電力）。履歴は 60 点（間隔×60）のリングバッファ（ネットワークの履歴は B/s のまま持ち、単位を変えると描き直すだけ）。
4. **スタートアップ**: 登録先ごとの provider。
   - 切り替えできる（v1）: HKCU `Run`→承認先 HKCU `…\Explorer\StartupApproved\Run`／HKLM `Run`（64bit view）→HKLM `…\StartupApproved\Run`／HKLM `Run`（32bit view＝WOW6432Node）→HKLM `…\StartupApproved\Run32`／ユーザーと共通のスタートアップフォルダ（Known Folder API）→各 scope の `StartupFolder`（値名はファイル名）。HKCU の Run は view 共有なので 2 回数えない。
   - 値は REG_BINARY 12 バイト（先頭 DWORD が状態、後ろ 8 バイトが無効にした FILETIME）。**有効＝2 か 6、無効＝3 か 7**。未知の値・型は表示だけで書き換えない。書くときは元の型・全バイト・「値が無かった」ことを記録し、戻せるようにする。無効化は先頭を 3、FILETIME を今に。有効化は 2 と 0。
   - 一覧だけ（v1）: タスクスケジューラのログオン起動・パッケージアプリの StartupTask。切り替えは v1.x。RunOnce・ポリシーは扱わないとヘルプに書く。
   - HKLM の書き換えは Helper。
5. **サービス**: 名前・表示名・状態・起動の種類・PID・説明。開始／停止／再起動は Helper（依存関係を表示して確認）。`*_PENDING`・checkpoint/wait hint を待ち、要求の成功と RUNNING/STOPPED への到達を分けて出す。途中失敗は「どこまで行ったか」を出す（自動で戻せるとは言わない）。起動の種類の変更は v1.x。
6. **ユーザー**: セッションの一覧（ユーザー名・状態は WTS）。CPU・メモリは Snapshot の SessionId で集計。行を開くとそのセッションのプロセス。他ユーザーのプロセスが見えない場合は「一部だけ」と書く。切断・サインアウトは v1.x。
7. **PCの構成**（旧称「PCの部品」。画面の名前は 2026-11 に変えた）: §7。左に部品の木、右に表。上に「型番・容量・接続・今の値」、下に専門項目を折り畳み。各項目に取得元。コピー（テキスト／JSON）。
8. **診断レポート**: 観測時間（10 秒既定）を選んで「作る」→ Markdown（AI に貼る用）と JSON。伏せ字の切替（既定オン、§9）。コピー・保存。AI への送信機能は持たない。
9. **点検**（0.4.0 から。パーツぐらしの点検を移して作り直した物。詳細は `docs/unify/DESIGN-A.md`）: 「システム」「負荷」「記憶媒体」「履歴」のタブ。システム＝Windows の状態・イベントログ・ドライバ等の確認。負荷＝CPU とメモリに決めた時間だけ負荷をかけて、止まらず計算が合うかを見る（いつでも止められる）。記憶媒体＝Windows が報告する健康状態と、前回の記録からの増え方。履歴＝保存した結果の一覧（読むだけ）。結果は `pcm-check/1` の JSON で `%LOCALAPPDATA%\PCMieru\checks\` に保存し、外へは送らない。「PC の構成」に構成コード（PCB1）の表示・コピー・保存を置く。

- テーマ: ライト／ダーク／Windows に従う。高 DPI（PerMonitorV2）。キーボードだけで全部操作できる（Del＝終了の確認、Ctrl+F＝検索、F5＝今すぐ読み直す、Space＝一時停止）。
- 色だけに頼らない（「高負荷」「取得できません」を文字でも出す）。ゲーム中の GPU 100% を異常扱いしない。「高負荷」と「故障の兆候」を分ける。
- 設定は `%LOCALAPPDATA%\PCMieru\gui.ini`（列幅・並び・タブ・間隔・テーマ・言語・ネットワークの単位・通信量の計測を起動時に始めるか）。
- ネットワークの単位（`net.unit`）: 4 つから選ぶ。「自動（bps）」（既定）・「Mbps 固定」・「自動（B/s）」・「MB/s 固定」（英語は Auto (bps)／Mbps (fixed)／Auto (B/s)／MB/s (fixed)）。10 進（1 kbps＝1000 bps、1 Mbps＝1,000,000 bps）で、バイトは 1 B＝8 bit、MB/s も 1,000,000 B/s。自動は有効数字 3 桁で bps→kbps→Mbps→Gbps（B/s→kB/s→MB/s→GB/s）と単位を替え、固定は小数 2 桁（0 でないのに 0.01 に満たない値は「<0.01 Mbps」）。ディスクとメモリの 1024 進の表記は変えない。変更は設定画面とプロセス画面の「表示する列」メニューのどちらでもでき、互いに同期し、開いている画面（プロセス・パフォーマンス・概要）はその場で書き直す。

## 6. 観察（「なぜ重い？」）と「これは何？」

- 観察は**根拠つきの事実と候補**だけ。例: 「CPU 全体は 15% ですが、論理 CPU 1 つが 100% です。1 つのスレッドで詰まっている可能性があります（候補）。上位: xxx.exe」。断定しない。
- 規則（v1）: 単一コア張り付き・コミット（CommitTotal/CommitLimit）が 90% 超・利用可能な物理メモリが少ない（AvailablePhysical）の 2 つは別々に評価・ディスク使用率 90% 超が 5 秒以上（応答時間つき）・1 プロセスがメモリの 50% 超・GPU 温度が高い（メーカー API の上限が取れたときだけその値と比べる）・ストレージの健康（NVMe の critical warning・予備領域・寿命の使用率）。
- 「これは何？」: よく見る Windows・ドライバ・ゲームランチャー等のプロセス **約 60 件**（v1。v1.x で増やす）の短い説明（日英）を同梱の JSON に持つ。一致は**パスと検証済みの署名者も見る**（名前だけで「安全」と言わない。`CompanyName` は書き換えられるリソースなので署名者とは別の欄。`C:\Windows\System32\svchost.exe` 以外の svchost は「場所が普通ではない」と出す）。
- 署名の確認: UI の外のスレッドで WinVerifyTrust（`WTD_UI_NONE`・`WTD_CACHE_ONLY_URL_RETRIEVAL`＝通信しない・`WTD_REVOKE_NONE`、STATEACTION_CLOSE を必ず）。埋め込み署名が無ければカタログ署名も見る。表示は「署名あり（オフラインで確認・失効は未確認）」。キャッシュはファイルのパス＋サイズ＋更新時刻で。

## 7. PC の部品（自前ドライバなし）

| 部品 | 取得元 | 主な項目 | 限界（画面にも書く） |
|---|---|---|---|
| CPU | CPUID 命令（System.Runtime.Intrinsics.X86）・`GetLogicalProcessorInformationEx`・SMBIOS Type 4・レジストリの ~MHz | 名前・ベンダ・ファミリ/モデル/ステッピング・コア/スレッド・P/E コア（効率クラス）・キャッシュ L1/L2/L3・命令セット（AVX2/AVX-512 等）・ソケット・基本クロック | 実効クロック・電力・温度は v1 では出さない（PawnIO なし） |
| メモリ | SMBIOS Type 16/17（`GetSystemFirmwareTable('RSMB')`）| スロットごとの容量・種類（DDR4/5）・速度/構成速度・メーカー・型番・ランク・電圧・フォームファクタ・最大容量・スロット数 | SPD の直接読み出しではない（XMP/EXPO・タイミングは出ない）。BIOS の空欄・誤記はそのまま出す |
| マザーボード/BIOS | SMBIOS Type 0/1/2/3 | メーカー・型番・リビジョン・BIOS のベンダ/版/日付・UEFI/セキュアブート・TPM の有無（`Tpm` は WMI だと管理者→v1 は `Win32_Tpm` を試して denied なら denied） | 電圧・VRM 温度は出ない |
| GPU | DXGI（アダプタ・LUID・専用/共有メモリ）・SetupAPI（ドライバ版・日付・PCI ID・場所）・レジストリ（`HardwareInformation.qwMemorySize`）・NVML/ADLX（温度・電力・電力上限・ファン・クロック・PCIe 世代と幅・VBIOS） | 上記 | Intel は IGCL を v1.x。メーカー API が無い物は温度なし |
| ストレージ | SetupAPI・`IOCTL_STORAGE_QUERY_PROPERTY`（デバイス・アダプタの記述子＝バス種別・型番・FW）・`IOCTL_DISK_GET_DRIVE_GEOMETRY_EX`・ボリューム・パーティション | 型番・容量・バス（NVMe/SATA/USB）・FW・TRIM・パーティション（GPT/MBR）と割り当てのドライブ文字・空き | |
| ストレージの健康 | NVMe: `StorageDeviceProtocolSpecificProperty` の SMART/Health log（通常権限で試し、denied なら Helper）。SATA: Helper の ATA pass-through（SMART 属性 5/9/12/194/197/198/199・241/242 は単位が不明なら単位不明と出す） | 温度・寿命の使用率・予備領域・書き込み量・電源投入時間・異常停止回数・メディアエラー・critical warning | USB の箱・RAID では取れないことが多い→ unsupported |
| NIC | `GetAdaptersAddresses`・`GetIfTable2`・SetupAPI・WLAN API | 名前・種類・リンク速度（＝実測ではない）・MAC（伏せ字の対象）・IP・DNS・ドライバ・Wi-Fi の SSID/帯域/信号（WLAN API） | |
| ディスプレイ | `QueryDisplayConfig`・`DisplayConfigGetDeviceInfo`・EDID（レジストリ `Device Parameters\EDID`） | 製造元・型番・製造年週・物理サイズ・ネイティブ解像度・今の解像度と Hz・HDR の状態・接続（HDMI/DP/内蔵）・どの GPU に挿さっているか | KVM・ドック・仮想画面で欠ける |
| オーディオ | MMDevice API | 出力/入力の機器・既定・形式（サンプルレート/ビット） | |
| USB | SetupAPI/CfgMgr32 | VID/PID・名前・階層・メーカー | 実際の給電 W は取れない |
| バッテリー | `GetSystemPowerStatus`・battery IOCTL | 残量・設計容量・満充電容量・劣化度・サイクル数（対応時）・本体のバッテリーか（USB 接続の UPS と区別） | デスクトップは「なし」 |
| OS | RtlGetVersion・レジストリ | 版・ビルド・起動時刻・稼働時間・電源プラン・仮想化（VBS/HVCI） | |
| 電源（PSU） | 出さない | — | 一般の ATX 電源は型番も W 数も読めない、と書く |

- 項目ごとの取得 API を分ける（r2 §1）: Secure Boot＝`GetFirmwareEnvironmentVariable` は権限が要るのでレジストリ `SecureBoot\State\UEFISecureBootEnabled`・TPM＝`Tbsi_GetDeviceInfo`・VBS/HVCI＝`Win32_DeviceGuard`（WMI、1 回だけ）。CPUID の対応命令と「OS が使える」（`IsProcessorFeaturePresent`・XGETBV）を分ける。メモリ速度は MT/s で（SMBIOS Type 17 の Speed は MT/s）。
- RSMB は provider 定数 `0x52534D42`、返りは `RawSMBIOSData` ヘッダー付き。
- EDID: 今の DisplayConfig の target の monitor device path → SetupAPI の device instance → hardware key の `Device Parameters\EDID`。レジストリの全走査はしない（過去の接続を今の画面として出さない）。checksum・拡張ブロック・EDID override を扱う。preferred timing を「ネイティブ」と断定しない（「推奨」と書く）。
- NVMe: 最小限のアクセス（0）と共有 Read/Write で開き `StorageDeviceProtocolSpecificProperty`（ProtocolTypeNvme・NVMeDataTypeLogPage・Health log 0x02）。返りの descriptor・offset・長さを確かめる。denied・unsupported・error を分ける。書き込み量＝Data Units×512,000 バイト（128bit は文字列）。寿命の使用率は 100 超もあり得る（clamp しない）。
- SATA SMART: Helper の固定の読み取り要求だけ（パーツぐらしの PartsLife.Check の解析を写す）。属性の raw を共通の温度・回数と決めつけない。
- Wi-Fi の SSID が取れないのは位置情報の同意のことがある→「プライバシー設定で拒否」と出し、Helper で迂回しない。
- 部品情報は「PCの構成」タブを開いたとき・CLI の `hw` のときに集める。キャッシュし、機器の変化（`WM_DEVICECHANGE`）で取り直す。WMI は毎秒呼ばない。
- 各項目に取得元と状態。
- 温度（CPU・マザー）は v1.x で LHM＋PawnIO を**任意の追加機能**として検討（PawnIO 自体もドライバで、導入に管理者が要る。既定では入れない）。

## 8. 操作と安全

- 操作の直前に ProcessKey で対象を引き直し、**開いた同じハンドルに**対して行う（ハンドルから `GetProcessTimes` で作成時刻を確かめる）。作成時刻が違えば「別のプロセスに変わりました」で止める。CLI で `--started-at` を省いたときは「今その PID のプロセス」を対象とし、そう表示する。
- 守るもの: PCミエル自身（GUI・CLI・Helper・NetMeter・SensorHost）・`IsProcessCritical`（PROCESS_QUERY_LIMITED_INFORMATION、out 引数が真）・保護プロセス（`GetProcessInformation(ProcessProtectionLevelInfo)` が PROTECTION_LEVEL_NONE 以外）・PID 0/4・Windows 中核（smss・csrss・wininit・services・lsass・winlogon・fontdrvhost・dwm を `%SystemRoot%\System32` のパスで。csrss/winlogon は対話セッションにもいる）。これらは終了・優先度・affinity・効率モードを出さない。**判定できなかった（問い合わせ失敗）ときも操作しない**（「守られているかを確かめられません」）。
- explorer.exe は「再起動」を別に用意する。
- 名前で終了（CLI）: 一致が複数なら一覧を出して止める。`--all` で全部。
- ツリーごと終了: その時点の子孫だけ。後から生まれた子は追わない。
- スタートアップの無効化は消さず戻せる。サービスの停止は依存を出して確認、前の状態を記録。
- 見るだけでは昇格しない。例外は §4.1 のネットワークメーターだけ（利用者が自分で入れる・UAC 1 回・読み取り専用・プロバイダは Kernel-Network に固定・ローカルの名前付きパイプ）。メーターは操作を受けない（Read と Stop だけ）。メーターのプロセス自体は、PCミエル自身として終了・優先度などを出さない。
- Helper（パイプは使わない。パイプを使うのは上のネットワークメーターだけ）: GUI/CLI が `ShellExecuteEx("runas")` で **要求をコマンドライン引数に固定して** 起動する（例 `PCMieru.Helper.exe service-stop --name Spooler --result <path> --nonce <乱数>`）。起動後に別の要求へ差し替えられない。1 回の UAC で 1 要求、終わったら終了。結果は終了コードと、呼び出し元が作った `%LOCALAPPDATA%\PCMieru\helper\<nonce>.json` への JSON（呼び出し元は nonce と一致する物だけ読む。結果は表示に使うだけ）。
  - 受ける要求（固定の表）: service-start/stop/restart（ローカル SCM・サービス名だけ）・startup-hklm-set（provider と値名と enable/disable だけ。キーのパスは受けない）・process-terminate/priority/efficiency（pid＋作成時刻。Helper 側で開き直し・守る判定をやり直す）・smart-read（物理ドライブ番号だけ。固定の SMART 読み取りだけで任意の IOCTL・ATA コマンドは受けない）・nvme-health（物理ドライブ番号だけ）・disk-health-all（物理ドライブ番号の一覧 `--drives 0,2,3` だけ。0〜255 の小さな整数・昇順・重複なし・16 個まで。パスは受けない。バスは Helper が自分で見分け、1 回の昇格＝UAC 1 回で全ドライブを読む。結果は `drive.<n>.*` のキーで返り、各ドライブが自分の code を持つ）。
  - 別の資格情報の UAC（標準ユーザーが管理者のパスワードを入れる）だと Helper のユーザーは別人になる。結果ファイルは呼び出し元が先に作って Helper は上書きするだけ（ACL は呼び出し元のもの）。
  - Helper とネットワークメーターは NativeAOT 単体で、system32 以外の DLL を読まない（発行時に検査）。ZIP の置き場所が利用者の書けるフォルダであることは残る危険。
  - Explorer の再起動は Helper ではなく呼び出し元のユーザーで行う（昇格した Explorer を作らない）。
- AI（MCP）に出さない物: 変更操作すべて（v1）、任意のシェル、メモリの読み取り・ダンプ、DLL の注入、ハンドルの強制クローズ、保護の迂回、ドライバ、電圧・クロック・ファン。
- DLL は `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)` で、メーカーの DLL は既知の場所から絶対パスで読む。

## 9. CLI（`pcmi.exe`）

```
pcmi ps      [--sort cpu|mem|io|gpu|name] [--top N] [--sample 1s] [--tree] [--json]
pcmi proc    <pid> [--json]                      詳細（パス・発行元・署名・親・コマンドライン）
pcmi hw      [all|cpu|memory|board|gpu|storage|network|display|audio|usb|battery|os] [--json]
pcmi health  [--json]                            ストレージの健康（denied なら --elevate で Helper）
pcmi perf    [--sample 1s] [--json]              全体の値
pcmi watch   [--interval 1s] [--top N] [--ndjson]
pcmi report  [--duration 10s] [--format markdown|json] [--no-redact] [-o file]
pcmi parts   --share [--include-usb] [-o file]   部品の型番だけの JSON（pcm-parts/1、9.1）
pcmi parts   --code [-o file]                   構成コード（PCB1）
pcmi check   system [--json] | storage [--elevate] [--json] | history [--json]   点検（§5 の 9）
pcmi karte   [--record]                        月ごとの記録（SSD・温度・GPU ファン。SPEC-RESALE §9）
pcmi kill    --pid N [--started-at T] [--tree] | --name X [--all]
pcmi priority --pid N <idle|below|normal|above|high>   （realtime は出さない）
pcmi eco     --pid N on|off                      効率モード
pcmi startup list|enable <id>|disable <id> [--json]
pcmi services list [--running] [--json] | start|stop|restart <name>
pcmi run     <command line>                      新しいタスク
pcmi mcp                                         MCP サーバ（stdio）
pcmi version
```

- stdout はデータだけ、診断は stderr。終了コード: 0 成功・1 一般の失敗・2 引数の誤り・3 対象なし・4 権限不足・5 守られた対象・6 複数一致。
- `ps` の CPU は差分が要るので、GUI が動いていなければ `--sample`（既定 1 秒）だけ測ってから返す。GUI が動いているときの共有は v1.x。
- 人向けの表は端末幅に合わせ、日本語の幅（全角＝2）を考慮。`--json` は §3 の形。
- 伏せ字（report と MCP の既定）: ユーザー名→`<user>`、ユーザーのフォルダ→`%USERPROFILE%`、PC 名→`<host>`、シリアル・MAC・IP・SSID→伏せる、コマンドラインは出さない。

### 9.1 型番だけの一覧（`pcmi parts --share`・形式 `pcm-parts/1`）

web-autoai.com の、ブラウザの中だけで動く道具（電力・互換性）に貼るための、**部品の型番だけ**の JSON。伏せ字ではなく**許可リスト**で作る（`PartsShare.Build` が `HardwareInfo` から決めた項目だけを専用の record に写し、手書きの書き出しがその record だけを書く）。ハードウェアの型に後から項目が増えても、ここへは混ざらない。

- コマンド: `pcmi parts --share [--include-usb] [-o file]`。`--share` が無いときは使い方の誤り（終了コード 2）。既定は標準出力へ（診断は stderr）。`-o` は UTF-8（BOM なし）でファイルへ、末尾に改行 1 つ。サイトを開く・送る機能は持たない（`--url` は付けない。貼るのは利用者）。
- GUI: 「PC の構成」の「型番だけコピー（サイト用）」。押すと、**コピーされる JSON そのもの**を小さなダイアログに表示し、「シリアル番号・MAC・PC の名前などは含みません」と添える。コピーはダイアログの［コピー］を押したときだけ。GUI では USB を含めない。集めている間とダイアログを開いている間はボタンを無効にし（二重起動しない）、集めるのに失敗したときはステータスバーだけでなくダイアログで知らせる。ダイアログの内容（JSON）は、自動操縦（スモーク・試験）でない限り `Dialogs.Log` にも残さない。
- 読む分類は CPU・メモリ・ボード・GPU・ストレージ・ディスプレイ・バッテリー（形態の判定用）だけ（`--include-usb` で USB を足す）。ネットワーク・オーディオ・Windows の分類は**要求しない**（MAC・IP・SSID・PC 名・ユーザー名を、そもそも読まない）。

```
{
  "format": "pcm-parts/1",
  "app": "PCMieru 0.5.0",
  "cpu":      [ { "name", "vendor", "cpuid": "ファミリ-モデル-ステッピング（10 進）" } ],
  "board":    { "manufacturer", "product" },
  "memory":   [ { "manufacturer", "partNumber", "type", "capacityBytes", "count" } ],
  "gpus":     [ { "name", "pciId": "VVVV:DDDD", "subsystemId": "VVVV:DDDD",
                  "observed": { "nvmlDefaultPowerLimitW", "formFactor": "desktop|laptop|unknown" } } ],
  "storage":  [ { "model", "bus", "capacityBytes", "count" } ],
  "displays": [ { "edidManufacturer", "edidProductCode", "edidModel", "physicalWidthMm", "physicalHeightMm" } ],
  "usb":      [ { "vid", "pid" } ]            // --include-usb のときだけ
}
```

- 1 部品 1 行。配列は常にある（空なら `[]`）。`board` は 1 項目も分からないときだけ無い。分からない項目は**省く**（空文字や 0 は書かない）。
- `board` は製造元と製品名だけ。**リビジョンは載せない**（SMBIOS の Type 2 の version 欄には、EC のファームウェアの版（`KBC Version 08.4F.00` など）や個体ごとの番号が入ることがあり、型番ではない）。
- メモリ・ストレージは、メーカー・型番・種類・容量が同じ物を 1 件にまとめて `count`。空きスロット（容量 0）は数えない。種類の綴りは `DDR3/4/5`・`LPDDR4/5`、バスは `NVMe`・`SATA`・`RAID`・`SCSI`。
- **`storage` は本体に付いているドライブだけ**。次は**常に**（`--include-usb` に関係なく）除く: USB 接続（USB メモリ・外付け SSD/HDD）・取り外せる媒体（`Removable`）・仮想ディスク（VHD/VHDX など Windows が載せた物＝バス Virtual / File-backed Virtual、型番に `virtual` を含む物。Hyper-V の `Msft Virtual Disk` など）・iSCSI・記憶域スペース・バスが読めない物（本体の物だと言える根拠が無い）。
- `cpuid` は 10 進の「ファミリ-モデル-ステッピング」（Windows の「Family 25 Model 97 Stepping 2」なら `25-97-2`）。16 進ではない。
- `gpus`: `pciId`・`subsystemId` は `VVVV:DDDD`（16 進 4 桁ずつ・大文字）で、その形の物だけ。**PCI の ID が無いアダプタ**（リモートデスクトップ・間接表示ドライバ・仮想アダプタ）と、Windows の「Microsoft Basic Render Driver」（Software のアダプタ）は載せない。
- `observed` は **NVIDIA で、ボード既定の電力上限（NVML の default power limit）が正しく読めたときだけ**。値は 10〜1500 W の範囲だけ採る。センサーホストは最初の読み取りが遅いことがあるので、その読み取りが時間切れだったときは GPU の分類を**もう 1 回だけ**読み直す（有界。それでも無ければ省く）。つまり **`observed` は「取れたら付く」ベストエフォートで、無いことがある**。`formFactor` は **SMBIOS の筐体の種類が決める**（ノート型系→laptop・デスクトップ型系→desktop・サーバー等その他の既知の種類→unknown）。**バッテリーを使うのは、筐体が `Other`・`Unknown`・名前の無い種類・読めないときだけ**で、そのときも「システムバッテリー（`CapSystemBattery`）の機器が実際に見えた」場合に限る（USB の UPS はバッテリーとして見えるので、デスクトップ＋UPS はデスクトップのまま）。ボード既定の W は、GPU の電力上限の `Detail` 文の「board default N W」から `GpuSensorMerge.TryParseBoardDefaultWatts` で読み戻す（書く側と読む側は同じファイルに置き、往復を試験する）。
- `displays`: EDID の製造元 3 文字（バイト 8〜9）・製品コード（**バイト 10〜11 をリトルエンディアンで 4 桁の 16 進**、例 `1234`）・モニター名（**記述子 0xFC だけ**。0xFF＝シリアル、0xFE＝指定なしの文字は読まない。0xFC が無ければ `edidModel` は省く。**0xFC が複数あれば記述子の順に連結してから前後を削る**）・物理サイズ mm。EDID から身元が 1 つも取れない画面（EDID の無い仮想ディスプレイを含む）は載せない。Windows 側の名前（`DisplayDevice.Model`）は使わない。
- `usb`（任意）: VID・PID の 4 桁（大文字）だけ。重複は 1 件に、並びは昇順。機器の名前・階層・メーカー名は載せない。**`--include-usb` の VID/PID は、特定の機器（セキュリティキーなど）を割り出せることがある**ので、付けたときだけ（既定では出さない・GUI では出さない）。
- **並びは決まっている**（Windows の列挙順に左右されない）: `gpus` は pciId・subsystemId・name、`storage` は bus・model・capacityBytes、`displays` は edidManufacturer・edidProductCode・edidModel・サイズの順（いずれも序数比較・無い項目が先）。`memory` は SMBIOS の順のまま。同じ PC なら出力は毎回同じ。
- 文字は印字できる文字だけにし（制御・書式・私用・未割り当て・**サロゲートは全部**＝BMP の外の文字（絵文字など）も落ちる、を捨てる）、空白を 1 つにまとめ、前後を削って、**64 文字まで**。

**絶対に入れない物**: シリアル番号（マザー・メモリ・ストレージ・GPU・ディスプレイ・USB・BIOS・筐体）・MAC・IP・DNS・SSID・PC の名前・ユーザー名・ファイルやフォルダのパス・日時（収集時刻・BIOS の日付・製造年週を含む）・ドライバ／BIOS／ファームウェア／OS の版・EDID の生のバイトや記述子・USB 機器の名前・プロセス情報。`app` に入れるのは PCミエル自身の版だけ。

- 試験: 取りこぼしの検出は、シリアル・MAC・名前・パス・版・日時の全部の欄に固有の目印を入れた偽の PC から文書を作り、目印が 1 つも出ないことを見る（併せて、その目印が**全部入りの JSON には出る**ことと、検出器が漏れを本当に拾うことを確かめる）。許可した項目の中の**悪意ある値**（リビジョンの `KBC Version 08.4F.00`・USB メモリ・外付け SSD・VHD）も出ないことを見る。EDID は、0xFF と 0xFE に目印の文字を入れた作り物と実機の EDID を実際の `DisplayBuilder` に通して、その文字が出ないことを見る（実機の EDID の試験は、シリアル文字が実際にある EDID が 1 つ以上あることも確かめ、空振りで通らないようにする）。並びは、入力を入れ替えても出力が同じことで見る。CLI は Fake の PC で、GUI はダイアログの表示とコピーの一致・ボタン・文言・二重起動の防止・失敗の表示で。

## 10. MCP（`pcmi mcp`）

仕様と設定例の正本は **`docs/MCP.md`**（ツール 19 本・すべて読み取りのみ、`annotations.readOnlyHint: true`。Claude Code・Claude Desktop・Codex の設定例もそこ）。ここには、設計の線だけを残す。

- stdio の JSON-RPC 2.0。protocolVersion は相手の要求が対応表（2025-06-18・2025-03-26・2024-11-05）にあればそれ、無ければ 2025-06-18。
- 返す文字列の中のプロセス名・ファイル名は**データ**として JSON に入れ、説明文に埋め込まない（指示の紛れ込み対策）。制御文字は escape。
- MCP の dispatcher は **読み取り専用のインターフェース（`IReadOnlyInsights` など）だけ** を参照する（呼べる窓口の数と名前は `docs/MCP.md`）。CLI のサブコマンドを名前で実行する作りにしない。readOnlyHint は注釈であって権限の境界ではない。
- 読み取りの裏で UAC を出さない（storage health の denied はそのまま返す）。
- 伏せ字を外す引数を tool に持たせない（外すのは起動時の `pcmi mcp --no-redact` だけ）。出力の直前に共通の redactor を通す（パス・UNC・エラー文・デバイス ID も）。
- 入力の schema・大きさの上限・観測は同時に 1 つ・stdin の EOF で終了・`notifications/cancelled` で観測を止める（ツールごとの時間と上限は `docs/MCP.md`）。
- 変更操作（終了など）の MCP 化は v1.x で「承認待ちの札を返し、人が GUI で対象を見て実行する」形を検討。AI が付ける `confirmed: true` を人の確認とみなさない。

## 11. 軽さの合格条件（公開前に実測、サイトに書くのはこの数字だけ）

この PC（7950X・64GB・Win11）で、1 秒間隔・プロセスタブ表示・既定の列・同じ窓の大きさ・GPU 採取あり:
- 外部の計測器（`tools/measure.ps1`）がプロセスの CPU 時間の差分と private bytes／作業セットを 1 秒ごとに読む。表示値を目で読まない。
- 「GUI だけ」と「GUI＋SensorHost の合計」の両方。作業セットの合計は共有ページの二重計上がある旨を書く。
- CPU は `CPU 秒 / 実経過秒 / 論理 CPU 数 × 100` と **CPU ms/秒（1 コア換算）** の両方。
- 起動直後 30 秒（部品のメタデータ集め中）と定常（その後 5 分）を分ける。3 回以上・PCミエルとタスクマネージャーを交互に、同時には動かさない。平均と最大。
- 起動は「一覧が描かれるまで」と「2 点目を取って CPU 値が出るまで」の 2 つ。warm＝直前に 1 度起動して閉じた後、cold＝OS 再起動後。
- OS build・電源プラン・ドライバ版・発行の設定を記録。
- 長時間: 2 時間・全タブを巡回・プロセスの生成消滅を繰り返す負荷で、private bytes とハンドル数が増え続けないこと。
- working set を強制的に削って数字を作らない。
- 目標（保証ではない）: private 100MB 未満・定常 CPU 平均 0.3% 未満かつ 10ms/秒未満（2 つは同じ値ではない。基準機の 32 論理 CPU では 0.3% は約 96ms/秒にあたり、きついのは 10ms/秒の方）・warm 起動 1 秒未満。

## 12. 試験

- CI（windows-latest）: SystemProcessInformation の解析（作ったバッファ・境界）・差分と PID の再利用・欠損の扱い・JSON の形（スナップショット試験）・SMBIOS の解析（実機の RSMB を保存した試料、シリアルは消す）・NVMe Health log・EDID・伏せ字・守る対象の判定・CLI の引数と終了コード・MCP の initialize/tools/list/tools/call。
- 実機（この PC）: 通常ユーザーで全タブ・権限拒否・スリープ復帰・SensorHost を止めたときの回復・UAC を断ったとき。
- ネットワークメーター（§4.1）: 計算の規則・通信・状態の遷移は偽物の起動と偽のチャネルで CI に載せる。実際の ETW とパイプは `[Trait("Category","RealMachine")]` の試験で、管理者のシェルでだけ動かす（昇格していなければ飛ばさず失敗させる）。内容: ループバックで 4 MiB を送り、自分の送信・受信の累積が各々ちょうどそれだけ増える／ループバックで一定の 4 MiB/s を流し、**基準の後の毎回の読み**が 4 MiB/s の ±30% に入る（最良の 1 回や平均では振れが隠れる）／メーターを殺すとセッションが残り、次の起動が引き継ぐ／親が終わるとメーターとセッションが消える／親の作成時刻が違う起動は終了コード 3 でセッションを開かない／本物のサンプラーとメーターの (pid, 作成時刻) が一致する。終わったら `logman query -ets` に `PCMieru.NetMeter.*` が残らないこと。
- CI の仮想機での成功を「ハードの対応を確かめた」と扱わない。

## 13. 版の線

- **v1.0**: §4〜§10 の全部（ただし「v1.x」と書いた物を除く）。プロセスごとのネット送受信量（§4.1 のネットワークメーター）を含む。任意で既定はオフ。メーターの UAC を通る起動と別資格情報の UAC は「未確認」に入れる。
- 確かめていない環境（Win10・AMD/Intel GPU・ノートとバッテリー・論理 CPU 64 超・別資格情報の UAC）は、該当する文書（`docs/ADMIN.md` など）と紹介のページに「未確認」と書いて出す。
- **v1.x**: 複数 group をまたぐ affinity・タスクスケジューラ/StartupTask の切り替え・プロセスごとのネット接続の一覧（GetExtendedTcpTable。§4.1 のメーターは量だけで接続は出さない）・ファイルを使っているプロセス（Restart Manager）・サービスの起動の種類の変更・ユーザーの切断・GUI と CLI のスナップショット共有・Intel IGCL・MCP の承認待ち操作・LHM＋PawnIO を任意で。
- **v2**: アプリの履歴・ダンプ・ハンドル/モジュール・ETW でのプロセスごとのディスク帰属。（プロセスごとのネット帰属は v1.0 に前倒しした＝§4.1。1 回きりの Helper ではなく、長く動く別のメーターで。）

## 14. 配布

- GitHub `goemon0000/pc-mieru`（公開）。タグ `v*` → Actions で試験・ビルド・Release。Release に付けるのは 3 つ: zip（`PCMieru-<版>-win-x64.zip`）・`PCMieru-<版>-win-x64.manifest.json`（pcm-bundle/1）・`SHA256.txt`（`.github/workflows/release.yml`）。
- 更新（自動更新・パーツぐらしの方式を元にした）は実装済み。設定が「通知」か「自動」のときだけ上の Release を見に行く。何を送るか・いつ・どこへは `docs/REDACTION.md` の「通信するもの（更新の確認）」。
- 0.10.0 までは未署名。その後の版は、自作の exe・DLL に SSL.com の証明書で署名してから公開する（手順は `docs/SIGNING.md`。CI は下書きまで）。署名しても、配布の実績が少ない間は SmartScreen の警告が出ることがある。警告の無効化は案内しない（「詳細情報→実行」の説明と SHA256 だけ）。
- 依存物のライセンス表記（NOTICE）を同梱。
- web-autoai.com に紹介ページ `/tools/pc-mieru`（内部 Git → 点検 → mark-reviewed → remote-build）。

# DESIGN-D — GPU 負荷点検（PCミエル v0.7.0）

**PCミエル v0.7.0｜SPEC-unify u0.5**

下書き: codex gpt-6.2-sol（2026-11-28）。点検と決定: Opus（司会 3ffd00f6）。**本文と §9 が食い違ったら §9 を取る**。実装、ビルド、実機試験は未実施。

## 0. 版の線

**確認済み。** 対象の PCミエルは `fe9deac`。旧コードは提供されたパーツぐらし v0.7.4（`25e4571`）の抜粋を参照する。本稿では現行 repo を `PC/`、旧コードの平置きディレクトリを `PL/` とする。

**仕様で決定済み。** D3D11 の整数計算と答え合わせを移す。開始前が **78 ℃以上なら開始しない**。実行中に **83 ℃以上を読んだら停止する**。対象 GPU の温度を読めることを負荷投入の条件とし、温度は点検自身が NVML で読む。公開の門はコンパイル時に決める。司会側が Win11 の RTX 5070 で所定の実機確認を終えてから、v0.6 より後の単独版として出す。オーナーの立ち会いは不要で、ゲーム中は実施しない。［`PC/docs/unify/SPEC-unify.md:26`、`:115`、`:220`、`:231`］

**設計。** 公開版は **v0.7.0**。公開前の実機試験は、門を閉じたソースからビルドした専用のテストアセンブリで行う。本稿はソースの読み取りに基づく。ビルド、実機試験、ファイル変更は行っていない。

## 1. 移植と置き場

**確認済み。** CPU 点検は `CpuCheckProcedure` が収集・負荷・判定をつなぎ、計算ループと実機セッションには差し替え口がある。GPU も同じ `ICheckProcedure` と `CheckRunner` の流れに載せられる。現行の NVML バインディングは **`PcMieru.SensorHost/Nvml.cs`** にある。Core の `GpuPowerSource` は ADLX の電力表示を分類する部品で、`GpuCollector` は DXGI・D3DKMT・SetupAPI による機器情報を扱う。Core の `ClocksEventReasons` は NVML の制限理由ビットの名前を持つ。［`PC/src/PcMieru.Checks/Load/CpuCheckProcedure.cs:17`、`:30`、`:49`、`PC/src/PcMieru.Checks/Load/CpuLoadSeams.cs:29`、`PC/src/PcMieru.Checks/Load/RealCpuTestSession.cs:13`、`PC/src/PcMieru.SensorHost/Nvml.cs:44`、`:68`、`PC/src/PcMieru.Core/Hardware/Sensors/GpuPowerSource.cs:4`、`PC/src/PcMieru.Core/Hardware/Collectors/GpuCollector.cs:35`、`:105`、`PC/src/PcMieru.Core/Contracts/ClocksEventReasons.cs:4`］

| 旧ファイル | PC での置き場と扱い |
|---|---|
| `PL/GpuLoadTest.cs` | **計算の進め方を移植し、実行と判定を書き直す。** `PC/src/PcMieru.Checks/Load/` に `GpuLoadTest.cs`、`GpuLoadSeams.cs`、`RealGpuTestSession.cs`、`GpuCheckProcedure.cs`、`GpuJudge.cs`。短いバッチ、休止、定期照合を持ち込み、温度・停止・進捗・結果を現行の点検契約へつなぐ。持続性は既存 `Steadiness` を使う。［`PL/GpuLoadTest.cs:145`、`:167`、`:227`、`:242`、`PC/src/PcMieru.Checks/Load/Steadiness.cs:27`、`:46`］ |
| `PL/D3D11Compute.cs` | **移植。** `Checks/Load/D3D11Compute.cs`。HLSL、CPU 参照計算、バッファー、event query を持ち込む。アダプター番号による再選択、待ち付き `Map`、HRESULT の一律例外化は置き換える。WARP の入口はテスト専用。［`PL/D3D11Compute.cs:34`、`:52`、`:69`、`:135`、`:152`、`:176`、`:273`］ |
| `PL/Nvml.cs` | **旧バインディングは廃棄。** 現行 `SensorHost/Nvml.cs` のバインディング、信頼済みの DLL 探索、必要な戻り値型を `PC/src/PcMieru.Core/Hardware/Sensors/` へ共有化する。SensorHost の既存 `Devices`・`ReadStatic`・`ReadLive` の呼び出しと値の意味を維持し、点検向けに対象ハンドルの温度だけを読む入口を足す。試験ログ用のクロック・電力・制限理由も同じバインディングで読む。［`PL/Nvml.cs:36`、`:66`、`:102`、`:119`、`PC/src/PcMieru.SensorHost/Nvml.cs:68`、`:103`、`:133`、`:181`、`:227`、`PC/src/PcMieru.SensorHost/VendorLibraries.cs:6`、`:47`］ |
| `PL/TimedReader.cs` | **待ち方を書き直す。** `Checks/Load/GpuTemperatureReader.cs`。専用スレッド 1 本、要求 1 件、期限切れ後の値を破棄する構造を移す。期限は単調時計、待ち側はキャンセル可能。旧 `InsideGuard` の解放判断は、成功後の NVML をプロセス寿命で保持する現行方式に合わせて置き換える。［`PL/TimedReader.cs:23`、`:39`、`:61`、`:82`、`:93`、`PC/src/PcMieru.SensorHost/Nvml.cs:38`］ |
| `PL/GpuAdapters.cs` | **照合を書き直す。** `Checks/Load/GpuLoadTarget.cs`。Core の `Hardware/Native/Dxgi.cs` で DXGI 列挙と LUID による D3DKMT 照会を再利用する。同じ Core のネイティブ層に、指定 LUID の `IDXGIAdapter1` を取得する内部入口を足す。Checks には既に Core の内部アクセス権がある。`Checks/Build/DxgiGpuReader.cs` は旧列挙を既に移した PCB1 用の経路で、`RawGpu` へ投影する。負荷には PCI function と実デバイスの照合が要るため Core 側を使う。［`PL/GpuAdapters.cs:26`、`:69`、`:89`、`PC/src/PcMieru.Core/Hardware/Native/Dxgi.cs:106`、`:166`、`:184`、`PC/src/PcMieru.Core/PcMieru.Core.csproj:19`、`PC/src/PcMieru.Checks/Build/DxgiGpuReader.cs:1`、`:38`、`:46`、`:124`］ |
| `PL/Features.cs` | **GPU の門だけ書き直す。** `Checks/Run/CheckFeatures.cs`。公開の可否をここに置く。［`PL/Features.cs:21`、`:24`、`:27`］ |
| `PL/GpuHangTests.cs` | **試験の意図を移植。** `PC/tests/PcMieru.Checks.Tests/Load/GpuHangTests.cs`。戻らない読み取り、要求を重ねないこと、ネイティブ呼び出し中の寿命、開始前と途中の停止を fake で固定する。［`PL/GpuHangTests.cs:10`、`:38`、`:52`、`:73`］ |
| `PL/ScanGpuSystemTests.cs` | **`GpuTests` だけ移植。** `Checks.Tests/Load/GpuLoadTests.cs` と `D3D11WarpTests.cs`。安全分岐は fake、COM と答え合わせは WARP。旧 DXGI 構造体のオフセット試験は現行 PCB1 側の `DxgiGpuReaderTests` と重複させず、負荷側には LUID・PCI の照合試験を置く。［`PL/ScanGpuSystemTests.cs:78`、`:101`、`:118`、`:137`、`:151`、`:168`、`PC/tests/PcMieru.Checks.Tests/Build/DxgiGpuReaderTests.cs:1`］ |

## 2. 門と呼び出し口

**確認済み。** `CheckRunner` は登録済みの手順を `SupportedKinds` に出し、登録のない種類を実行前に拒む。仕様 §4.6 では、負荷の実行は GUI に限る。CLI は `check system`・`check storage`・`check history`、MCP は保存済みの結果を読む `get_check_history` を持つ。MCP の `kind` は `tools/list` のスキーマと呼び出し時のパーサーの両方に関わる。［`PC/src/PcMieru.Checks/Run/CheckRunner.cs:32`、`:45`、`:51`、`PC/docs/unify/SPEC-unify.md:118`、`PC/src/PcMieru.Cli/Commands/CheckCommand.cs:25`、`:117`、`PC/src/PcMieru.Cli/Mcp/McpTools.cs:130`、`:153`］

**設計。** `CheckFeatures.cs` に `internal const bool GpuLoadEnabled = false;` を一つ置く。公開層には読み取り専用のプロパティを出す。既定の Runner は門が開いたビルドでだけ `GpuCheckProcedure` を登録する。手順・実機セッションの入口は内部に置く。閉じたビルドの通常 Runner へ `CheckKind.Gpu` を直接渡しても、実行 ID の発行、履歴作成、NVML 初期化、D3D デバイス作成より前に拒む。環境変数、レジストリ、起動引数による切り替え口は設けない。

| 面 | 門が閉じているとき | 門を開いたとき |
|---|---|---|
| GUI | 負荷タブの GPU ボタン・機器選択・GPU 用の操作を生成しない。 | 負荷タブに GPU を追加する。 |
| CLI | `check gpu` は未知の動詞。ヘルプとコマンド候補にも出さない。 | 実行入口は GUI のみ。`check history` が保存済み GPU 結果の種類名を表示する。 |
| MCP | GPU 実行ツールは存在しない。`get_check_history` の明示 `kind` 候補に `gpu` を載せず、直接送っても引数エラー。 | `get_check_history` のスキーマと引数検証に `gpu` を加える。保存済みの一覧・詳細だけを返す。 |

`CheckKind.Gpu` と履歴のデコーダーは実装段階から持たせる。門は実行と新規発見の制御に使い、ロールバック時も既にある履歴は汎用の一覧や `runId` で読める。実機試験の保存先は一時ディレクトリとし、通常の履歴に試験結果を混ぜない。MCP の読み取り専用境界と履歴の伏せ字をそのまま通す。［`PC/src/PcMieru.Checks/Serialization/CheckHistoryReader.cs:83`、`PC/src/PcMieru.Checks/History/IReadOnlyCheckHistory.cs:5`、`:28`、`PC/src/PcMieru.Cli/Mcp/McpTools.cs:146`、`PC/docs/MCP.md:89`］

**固定試験。** `GpuReleaseGateTests` に `Assert.False(CheckFeatures.GpuLoadEnabled)` を置く。登録、GUI、CLI、MCP の試験は門の値に応じた公開面を検査する。閉じた状態の試験では、通常経路から実機ファクトリーが呼ばれた回数も 0 と確認する。GPU の手順そのものは内部の注入点から常に単体試験できる。開門のコード差分は定数の **1 行** と、固定試験の `False` → `True`。`docs/MCP.md` と公開版の変更点はその版で更新する。

## 3. 対象 GPU と温度の監視

### 3.1 対象を決める

**確認済み。** 旧版は DXGI と NVML を PCI bus/device で突き合わせ、D3D11 を DXGI の列挙番号で開く。旧コードには同じ RTX 5070 が別 LUID でもう 1 枚見えた記録がある。現行 SensorHost の照合も監視値を表示するためのもので、D3D11 の実行対象を確定する処理ではない。Core の D3DKMT 照会は bus/device/function を返し、ハイブリッド機のフラグは取得できる場合だけ返す。［`PL/GpuAdapters.cs:26`、`:49`、`:66`、`PL/D3D11Compute.cs:76`、`PC/src/PcMieru.SensorHost/GpuSampler.cs:76`、`:82`、`PC/src/PcMieru.Core/Hardware/Native/Dxgi.cs:166`、`:184`、`:193`］

**設計。**

1. 一覧の候補は、PCI アドレスが取れる NVIDIA の DXGI ハードウェアアダプター。ソフトウェア、表示専用の別名、AMD・Intel を候補から外す。候補 1 枚ならその名前を表示し、複数なら型番と PCI アドレスを表示して利用者に 1 枚選ばせる。選んだ機器で条件を満たせなければその回は開始を拒否する。ノートの NVIDIA dGPU にも同じ条件を適用する。iGPU だけの機械では対象なしを表示する。
2. 開始時に選択した LUID を再照会する。共有 NVML の PCI 情報から新たに function まで取り、DXGI/D3DKMT の bus/device/function と一対一で照合する。D3DKMT 側に domain がないので、初版の対応は NVML の PCI domain がすべて 0 と確認できる構成に限る。列挙の失敗・打ち切り・アドレスの欠落で一意性を確認できない場合、該当なし、同一 PCI への複数候補、選択後の構成変更は拒否する。名前、VRAM 容量、列挙順による推定は使わない。
3. 温度と試験ログは、照合した NVML デバイスのハンドルを使う。D3D11 には指定 LUID の `IDXGIAdapter1` を渡し、作成後にデバイスから引き直した LUID とソフトウェアフラグを照合する。失敗・不一致・取り外しはその回を終える。自動選択、WARP フォールバック、デバイスの作り直しによる続行は行わない。［旧版の作成後の照会は `PL/D3D11Compute.cs:243`］

### 3.2 温度・欠測・ハング

**確認済み。** 旧版は開始前に温度を読み、実行中は 500 ms ごとに読み取りを試み、3 回連続の欠測で停止する。個々の読み取りは既定 1.5 秒待つため、旧コードの「3 回」は最後の有効値から 1.5 秒という上限を意味しない。また、旧校正の最初の `Dispatch` は停止条件の確認より先にある。［`PL/GpuLoadTest.cs:22`、`:88`、`:103`、`:115`、`:123`、`:134`、`:227`、`PL/TimedReader.cs:39`］

**設計。**

- 実機セッションは点検プロセス内で NVML を直接開く。初期化、列挙、温度読み取りは UI と D3D の実行スレッドから外す。初期化と照合は合計 **5 秒**で見切る。初回の有効な値が **78 ℃未満**であることを D3D デバイス作成前に確認する。作成後、校正の初回投入直前にも新しい温度を取得し、同じ開始条件を確認する。開始拒否では校正を含め `Dispatch` は 0 回。
- 実行中は単調時計の **500 ms** 刻みで温度読み取りを要求する。待ちは各 **500 ms** まで、同時に 1 件。有効な読み取りは正常な戻りコードと妥当な GPU 温度を持つものとする。エラー・欠測・期限切れを検知した時点で新規投入を保留する。期限内に得た新しい安全な値で再開できる。3 回連続で欠けるか、最後の有効値から **1.5 秒**経過した時点の早い方で停止を確定する。遅れて返った値を次の要求に流用しない。
- 有効値が **83 ℃以上**なら、その値と時刻を保存し、その場で停止を確定する。最高温度は監視の全有効サンプルから取る。実行時間の終了、利用者停止、熱停止、測温不能、D3D 異常はスレッド間で共有する終端状態に一度だけ確定する。先に確認した温度異常や計算不一致は、別の終端理由が付いても結果に残す。
- NVML は成功後のライブラリと初期化をプロセス寿命で保持する。読み取り中に `nvmlShutdown` や `FreeLibrary` を呼ばない。期限切れの呼び出しが残っている間は、同じ実機読み取り枠に新しいスレッドや要求を足さない。温度監視の経路で `ReadLive` 一式を呼ばない。試験用の電力・クロック・制限理由の取得やログ I/O は別枠で行い、遅延は欠測として記録する。SensorHost の停止・再起動で監視の状態は変わらない。［共有化前の寿命は `PC/src/PcMieru.SensorHost/Nvml.cs:38`、`:103`、一括読み取りは `:227`、`:264`］

### 3.3 D3D11、取り外し、終了の上限

**設計。** D3D11 の作成、操作、解放は専用スレッド 1 本に所有させる。製品経路の GPU 負荷は同時に 1 回。別 GUI インスタンスも同じ Windows セッション内では名前付きミューテックスで競合を拒む。30 ms を目安に校正し、初回は旧版の 64 反復から始める。旧版の 4096 グループ、75% の稼働率目安を初期値とし、校正中にも休止と停止確認を適用する。校正後の休止は、直前のバッチだけでなく計測開始からの累計で決める（休止 = 投入に要した時間の合計 ÷ 稼働率 − 計測開始からの経過時間、0 以下なら休まない）。照合・タイマーの遅れ・許可待ちで失った時間は次の休止が埋めるので、計測した稼働率は目安に収束し、超えない。大きな停止は 0.25 秒分までしか取り戻さない。校正後の各バッチは前バッチの完了を待ってから投入する。最初の完了バッチと以後約 2 秒ごとに、最大 256 個を同じ seed・反復数の CPU 参照値と照合する。不一致は記録してその回を打ち切る。［`PL/GpuLoadTest.cs:27`、`:167`、`:181`、`:230`、`PL/D3D11Compute.cs:34`、`:52`］

- 校正を含む全投入の直前で、停止・温度・試験期限を確認する。終了判定と投入の許可は同じ状態で直列化し、ネイティブ呼び出し中はその状態のロックを持たない。停止確定後に新しく許可される投入は 0 件。先に許可された 1 件は投入済み相当として扱い、完了まで計測する。バッチ間の休止は停止で起こす。
- `Dispatch` と、照合の `CopyResource` から読み戻し完了までに、それぞれ **1.5 秒**の期限を置く。照合は staging コピーの完了を query で確認し、`Map` は `DO_NOT_WAIT` を用いて未完了を期限内で扱う。HRESULT を保持し、`DEVICE_REMOVED`・`DEVICE_RESET`・`DEVICE_HUNG` を記録する。戻る場合は `GetDeviceRemovedReason` も採る。TDR の設定変更や失われたデバイスへの再投入は行わない。［旧 `Dispatch` のポーリングと待ち付き `Map` は `PL/D3D11Compute.cs:152`、`:176`］
- **停止要求から負荷手順が戻るまでの設計上限は 2 秒**。例外として、GPU を選んでいる最中の停止だけは SelectBound（5 秒）まで待つ。待ちは LongRunning のスレッド上で行い UI スレッドを塞がず、その間 GUI は停止中の表示（「停止中」「停止待ち」）を出す。履歴の保存時間は別に計測する。ネイティブ呼び出し自体が返らない場合は、監督側が結果を封印し、「GPU の終了を確認できない」と表示する。所有スレッドの外から COM を解放せず、そのプロセスでは GPU 負荷の再試行を禁止する。所有スレッドが戻った場合は後始末だけを行い、遅い通知や値を捨てる。2 秒はアプリの待ち時間の上限であり、ドライバー内に残った仕事を Windows が回収する時刻は実機で確認する。
- 通常の窓閉じでは既存 `CheckCloseGuard` が停止を確認し、停止・保存を最大 15 秒待ってから閉じる。明示的なアプリ終了も同じ停止要求へつなぐ。Windows 終了やタスクマネージャーからの終了では、現行どおり停止を要求して閉じる。OS 終了で閉じられたときの待ちは 3 秒で、GPU の選択が遅い回は停止の結果が保存されないことがある。OS による強制終了時の履歴保存は保証できない。タブ移動では実行を維持し、負荷タブに戻れば進捗と停止操作を表示する。［`PC/src/PcMieru.Gui/Checks/CheckController.cs:169`、`:197`、`PC/src/PcMieru.Gui/Checks/CheckCloseGuard.cs:24`、`:51`、`:111`、`PC/src/PcMieru.Gui/Shell/MainForm.cs:582`、`:628`］

## 4. 画面、結果、記録

### 4.1 GUI と進捗

**確認済み。** 負荷タブには CPU・メモリの選択、30・120・300 秒、進捗バー、現在の速さ、停止操作がある。`CheckProgress` は段階、経過、目標、直近の速度と単位を持ち、Runner は進捗の受け手を無期限には待たない。［`PC/docs/unify/SPEC-unify.md:52`、`:84`、`:89`、`PC/src/PcMieru.Checks/Run/CheckRequest.cs:10`、`PC/src/PcMieru.Checks/Run/CheckProgress.cs:25`、`PC/src/PcMieru.Checks/Run/CheckRunner.cs:25`、`:76`、`PC/src/PcMieru.Gui/Checks/LoadCheckTab.cs:12`、`:71`、`:121`］

**設計。** GPU も **30 秒／2 分／5 分、既定 30 秒**。`CheckRequest.AllowedDurations` を使い、昇格は不要。初回投入から校正を含む実行時間を単調時計で数える。機器照合と開始前の温度取得は「取得中」として表示する。実行中はおよそ 1 秒ごとに経過・目標・直近の `Giter/s` を既存の進捗へ渡す。速度は完了した計測バッチの要素数 × 反復数を実経過秒と \(10^9\) で割る。この試験内の反復速度として日英で表示する。校正しか済んでいない間は速度を空欄にする。実行中は種類・機器・時間の変更を止め、停止要求後は「停止中」を出す。［旧版の速度計算は `PL/GpuLoadTest.cs:167`、`:185`、`:277`。現行の表示口は `PC/src/PcMieru.Gui/Checks/CheckFormat.cs:585`、`:605`］

### 4.2 `pcm-check/1` の判定表

**確認済み。** 現行の表記は `ok`（pass）、`caution`（warn）、`check`（fail 相当）、`unavailable`、`info`。総合は `check > caution > unavailable > ok` で、`info` は除外する。判定する行に値がなければ `unavailable`。値と `reason` を併記できるのは `partial` のみ。CPU 点検は検出済みの不一致を停止後も保持する。実行の `outcome` と保存成否は別である。［`PC/docs/unify/DESIGN-A.md:101`、`:103`、`:468`、`:504`、`:514`、`PC/src/PcMieru.Checks/Contracts/CheckEnums.cs:19`、`:38`、`PC/src/PcMieru.Checks/Contracts/CheckResultValidator.cs:299`、`:387`、`PC/src/PcMieru.Checks/Run/CheckRun.cs:21`］

**設計。** `kind: gpu` を追加する。全行が 1 回に 1 件なので、機器名は `gpu.adapter` に置き、履歴に LUID・PCI アドレス・NVML のデバイス番号を保存しない。温度行の `source` に `nvml` を追加する。温度の閾値と、旧版の速度を `info` とする扱いは以下に固定する。［旧判定は `PL/GpuLoadTest.cs:242`、`:254`、`:262`、`:267`、`:277`。登録と検証は `PC/src/PcMieru.Checks/Contracts/CheckItemRegistry.cs:166`、`:245`、`:294`、`PC/src/PcMieru.Checks/Contracts/CheckEnums.cs:72`］

| ID | 型・単位・出所 | 判定 |
|---|---|---|
| `gpu.safety` | bool・`load` | 所定時間を完走し、安全停止なし → `true / ok`。開始前 78 ℃以上 → `false / caution`。実行中 83 ℃以上 → `false / check`。測温喪失で投入停止 → `false / caution / partial`。D3D デバイス消失・リセット・ハング → `false / check / partial`。D3D 応答期限切れ → `false / caution / partial`。対象なし、照合不能、開始前欠測・期限切れ → `null / unavailable` と該当 `reason`。利用者停止で異常未確認 → `null / unavailable / partial`。 |
| `gpu.adapter` | text・`dxgi` | 型番。`info`。 |
| `gpu.duration` | number・`s`・`load` | 初回投入から新規投入の終了確定までの実秒。開始拒否は 0。`info`。 |
| `gpu.batches`、`gpu.checked_values` | int・`count`・`load` | 完了した計算バッチ数、照合した値の数。`info`。 |
| `gpu.compute_errors` | int・`count`・`load` | 1 以上 → `check`、根拠 `compute_mismatch`。照合あり・不一致 0・完走 → `ok`。照合 0 → `null / unavailable / partial`。途中終了で照合あり・不一致 0 → `0 / unavailable / partial`。 |
| `gpu.start_temperature` | int・`°C`・`nvml` | 開始可否の判定に使った温度。`info`。 |
| `gpu.peak_temperature` | int・`°C`・`nvml` | 監視中に実際に取得した最高値。投入後に 83 ℃以上 → `check`、80 ℃以上 83 ℃未満 → `caution`、80 ℃未満で完走 → `ok`。投入前に拒否した回は `null / unavailable`。そのときの温度は `gpu.start_temperature` に残す。 |
| `gpu.throughput` | number・`Giter/s`・`load` | 校正後の完了反復数を校正後の経過秒で割った平均。`info`。 |
| `gpu.steadiness` | number・`%`・`load` | `Steadiness` を共用。先頭 2 サンプルを除き最低 6 サンプル。序盤・終盤各 1/3 の比が 70% 未満 → `check`、90% 未満または CV が 0.10 超 → `caution`、それ以外 → `ok`。不足時は `unavailable / partial`。［`PC/src/PcMieru.Checks/Load/Steadiness.cs:15`、`:27`、`:36`、`:46`］ |
| `gpu.variation` | number・`%`・`load` | CV × 100。`info`。 |

`gpu.safety` の固定根拠コードは `gpu_target_unavailable`、`gpu_target_mismatch`、`gpu_start_hot`、`gpu_thermal_stop`、`gpu_temperature_unavailable`、`gpu_device_lost`、`gpu_device_timeout`。`gpu_shutdown_unconfirmed` は終了を確認できなかった場合の固定注記。登録表と日英表示へ追加し、自由文のドライバーエラーやパスは履歴に入れない。試験ログには HRESULT と NVML 戻りコードを別途残す。

所定時間の完走は `completed`。開始条件による拒否も `completed` とし、投入 0 件と拒否理由を残す。利用者停止・熱停止・測温喪失・不一致による打ち切りは `stopped`。D3D 初期化に失敗した回、デバイス消失、D3D 応答期限切れは `failed` とし、`CheckRunFailureCodes` に `gpu_compute_failed` を追加する。異常前に確認した値は保持する。途中終了した回の途中値には `partial` を付け、`ok` になり得た判定行を `unavailable` に落とす。判定が確定した後に届くキャンセルで結果を変えない。［`PC/docs/unify/DESIGN-A.md:86`、`:87`、`PC/src/PcMieru.Checks/Run/CheckProcedure.cs:27`、`:52`、`PC/src/PcMieru.Checks/Run/CheckRunner.cs:94`、`:104`、`:120`、`:162`］

### 4.3 履歴と記録

**設計。** GPU も既存 `CheckRunner` の検証・保存を使い、`%LOCALAPPDATA%\PCMieru\checks\gpu-<UTC>-<runId:N>.json` に保存する。保持は種類ごとに 200 件。GUI の履歴は `RunFinished` で更新し、保存失敗時は画面に結果と保存状態を出す。v0.6 の既存結果を読み直す試験と、旧読取側が `gpu` を将来の種類として保持する試験を置く。［`PC/src/PcMieru.Checks/History/CheckHistoryStore.cs:86`、`PC/src/PcMieru.Checks/History/CheckHistoryNames.cs:45`、`PC/src/PcMieru.Checks/History/CheckHistoryScanner.cs:99`、`PC/src/PcMieru.Checks/Serialization/CheckHistoryReader.cs:83`、`PC/src/PcMieru.Gui/Checks/ChecksPage.cs:174`］

記録タブの `pcm-run/1` は、利用者が開始していれば同時に使える。負荷点検から記録を自動で開始・停止せず、必要なら既存の負荷開始・終了の印を手で付ける。通常の記録は Snapshot の GPU 使用率・温度・電力・クロック・制限理由・取得元をそのまま採る。実機試験の毎秒ログは点検専用で、SensorHost 値の再掲を新しい NVML 読み取りとして数えない。`PCB1`、`pcm-parts/1`、`pcm-run/1`、AI 向け書き出しの形式に変更は要らない。［`PC/docs/unify/SPEC-unify.md:124`、`:127`、`:138`、`PC/src/PcMieru.Core/Collection/RecordingSampleBuilder.cs:25`、`PC/src/PcMieru.Gui/Checks/RecordTab.cs:397`、`:437`］

## 5. 試験

| 層 | 確認すること |
|---|---|
| 単体・fake | 仮想時計、温度、DXGI/NVML 照合、計算セッションを差し替える。開始前 77・78・79 ℃、温度なし・エラー・値域外・期限切れ、デバイス作成後に 78 ℃へ到達、実行中 82 → 83 ℃、途中欠測から復帰、3 回欠測、鮮度期限、キャンセルと熱停止の競合を確認する。開始拒否は D3D 作成前と作成後を区別し、どちらも `Dispatch` 0。校正初回を含む全投入について停止後の新規許可 0 を確認する。［`PL/ScanGpuSystemTests.cs:101`、`:110`、`:118`、`:137`、`:151`］ |
| ハング・解放 | 開始前・途中の読み取りをイベントで止め、期限、遅い値の破棄、同時呼び出し最大 1、実行中の解放なしを確認する。D3D 作成・`GetData`・読み戻し・解放が返らない場合も、停止手順の上限、結果の封印、再試行の拒否、戻った所有スレッドだけが後始末することを確認する。fake の待ちは試験の `finally` で解除する。［`PL/GpuHangTests.cs:10`、`:38`、`:52`、`:73`］ |
| 照合・WARP | 同型複数、複数 domain、同一 bus/device の別 function、別名 LUID、列挙順の入れ替わり、選択後の抜去、実デバイスの LUID 不一致を fixture 化。Windows の WARP で `cs_5_0` をコンパイルし、実デバイスがソフトウェアと確認できてから CPU 参照値と比較する。実 GPU の試験とは分ける。［`PL/ScanGpuSystemTests.cs:81`、`:88`、`:168`、`PL/D3D11Compute.cs:243`］ |
| 契約・公開面 | `completed`・`stopped`・`failed`・開始拒否・保存失敗の JSON と厳格バリデーター。`partial` と不一致の保持、`info` の総合除外、既存履歴の読み戻し。GUI の時間・機器選択・進捗・タブ移動・停止・窓閉じ、CLI の `check gpu` 拒否、MCP の `tools/list` と明示 `kind` の一致、`runId` の読み取りと伏せ字。fake smoke から本物の GPU が開かれないことも検査する。 |
| `RealMachine` | RTX 5070 上で実 GPU に作成されたこと、ドライバーからの温度・クロック・電力・制限理由、実際の照合、温度停止、利用者停止後の負荷消失を確認する。TDR やドライバーハングを実機で故意に起こす試験は含めず、HRESULT と停止処理は fake で再現する。通常 CI とリリースのテストは既に `Category!=RealMachine`。［`PC/.github/workflows/ci.yml:29`、`:38`、`PC/.github/workflows/release.yml:42`、`:45`］ |

実 GPU を動かす試験は、通常のソリューションや配布物に含めない `PC/tests/PcMieru.GpuTrial.Tests/` に置き、`[Trait("Category", "RealMachine")]` を付ける。テストアセンブリは内部の手順組み立て口から製品と同じ実機セッションを組む。製品の公開 Runner の門は閉じたままにする。専用プロジェクト名と以下の試験クラス名は実装時にこの設計に合わせる。

## 6. Win11 RTX 5070 の実機確認

**設計。** 78 ℃以上の開始拒否は **温度入力の差し替えで確認する**。そのための加熱は行わない。83 ℃停止は注入値の境界試験に加え、実際の NVML の値が通常の冷却状態でその閾値に達した回を公開判定に使う。

1. **準備。** 対象コミット、OS ビルド、ドライバー版、GPU 名、DXGI LUID と NVML の PCI アドレス、門が `false` であることを記録する。通常権限で行う。`game-running.sh` で空きを確認し、`pc-share.sh lease pcmi-gpu-trial 30 gpu` で一連の試験をまとめて確保する。共有の背景処理が引くまで 60 秒待ち、実行の直前にも空きを確認する。ゲーム・録画等が始まった場合は負荷を止める。終了時に `pc-share.sh release pcmi-gpu-trial`。［ホストで確認したスクリプトは `C:/Users/Administrator/scripts/game-running.sh:5`、`:16`、`:35`、`C:/Users/Administrator/scripts/pc-share.sh:8`、`:51`、`:60`］
2. **毎秒ログを先に確認。** 無負荷 **10 秒**の基準を採る。試験開始前から停止後 **10 秒**まで、1 秒ごとに UTC・単調時刻・取得時刻、対象機器、NVML GPU 温度、Graphics MHz、電力 W、制限理由の生マスクと名前、GPU 使用率、各読み取りの戻りコードと欠測を記録する。温度判断に使う 500 ms 側の値と時刻、最初・最後の投入許可、完了バッチ数、停止要求・終了確定・COM 解放の時刻もイベントとして残す。制限理由は既存ビット名で表示し、未知ビットは生値で保持する。［`PC/src/PcMieru.SensorHost/Nvml.cs:74`、`:88`、`:264`、`PC/src/PcMieru.Core/Contracts/ClocksEventReasons.cs:4`、`:30`］
3. **投入しないケース。** `GpuRefusalTrial` で本物の RTX 5070 を対象として照合し、判定に渡す値だけを 78 ℃、79 ℃、温度なし、読み取り期限切れに差し替える。実際の NVML 値と注入値はログの別欄に記録する。期待する拒否理由、校正を含む `Dispatch` **0 回**、使用率・電力に点検による立ち上がりがないことを確認する。実機セッションを作った後に開始前の再読が 78 ℃以上になるケースでも投入 0 とする。
4. **30 秒と途中停止。** `GpuLiveTrial` で開始温度が 78 ℃未満の回を使う。まず 30 秒を実行し、対象 LUID、一致した照合値、温度・使用率・速度の推移、D3D の終了を確認する。次の回はバッチ完了と照合を確認してから、停止ボタンと同じキャンセルを送る。別の短い回では負荷中に判定用の温度を欠測させ、投入保留と停止を確認する。どの停止でも新規投入許可は 0、停止要求から負荷手順の復帰は **2 秒以内**、COM 解放を確認する。停止後 10 秒の窓で、使用率と電力が事前のアイドル帯へ戻ることを確認する。背景負荷で帰属が判別できなければその回を取り直す。
5. **83 ℃の確認。** 最初に `GpuLiveTrial` の注入ケースで `82 → 83` の境界を通す。実温度は別欄に残し、実測値が上限に達した場合にも停止する。次に通常冷却・通常設定で開始条件を満たす回を選び、30 秒で閾値に届かなければ、必要に応じて既存の 2 分、5 分へ順に延ばす。外部負荷で温めたり冷却・電力の設定を変えたりせず、最初の有効な **83 ℃以上**のサンプルで停止確定、以後の新規投入許可 0、COM 解放と負荷消失を確認する。サンプル間で閾値をまたいだ場合は、直前値・最初の到達値・両時刻を残す。自然に届かなければ、実測による熱停止は未確認として門を閉じたままにする。
6. **判定。** 4 条件のログと `pcm-check/1` をコミット単位で残す。開始 78 ℃以上、開始前に温度を読めない場合、実行中の実測 83 ℃以上、停止後の負荷消失が揃って合格。センサー全項目が採れたこと、停止が別の負荷やドライバーリセットに由来していないことも確かめる。試験中に TDR、再投入、解放未確認、ログ欠落があれば公開判定を保留し、原因を直して該当試験をやり直す。［要求は `PC/docs/unify/SPEC-unify.md:115`、`:231`］

実装後、手順 3 の拒否ケースから、手順 4・5 の商用ドライバーを使うケースへ進む。

```powershell
dotnet test tests/PcMieru.GpuTrial.Tests/PcMieru.GpuTrial.Tests.csproj -c Release --filter "Category=RealMachine&FullyQualifiedName~GpuRefusalTrial" --logger "console;verbosity=detailed"
dotnet test tests/PcMieru.GpuTrial.Tests/PcMieru.GpuTrial.Tests.csproj -c Release --filter "Category=RealMachine&FullyQualifiedName~GpuLiveTrial" --logger "console;verbosity=detailed"
```

## 7. Sonnet 作業順

各段階で `dotnet build PcMieru.slnx -c Release` とその段階の対象テストを通す。最終段階では `dotnet test PcMieru.slnx -c Release --filter "Category!=RealMachine"` を通す。実機を動かすのは手順 6 以降に限る。

1. **契約と門。** `CheckKind`、項目登録・根拠コード、`CheckFeatures`、既定 Runner の登録条件、固定試験を入れる。この段は GPU 手順を未登録のまま完了できる。**司会側**は閉門時の直接要求が実行前に拒否され、v0.6 の履歴が読めることを確認する。
2. **共有 NVML と DXGI。** 現行 SensorHost の使い方を維持して NVML を共有化し、温度専用の入口と PCI function を追加。Core の LUID 取得を負荷向けに使い、一対一の照合を fixture で固める。**司会側**はバインディングが 1 本であること、同型・別名・曖昧な構成の拒否、PCB1 golden と SensorHost の既存試験を確認する。
3. **温度監視、計算、終了処理。** fake と WARP を先に通し、監視、期限、校正、readback、COM 所有、停止時の隔離を入れる。製品 Runner は閉門のまま。**司会側**は校正初回を含む投入直前の判定、読み取り・D3D ハング時の上限と資源の寿命、WARP の答え合わせを確認する。
4. **点検手順と履歴。** 実機セッション、`GpuCheckProcedure`、`GpuJudge`、進捗、結果確定と保存をつなぐ。**司会側**は開始拒否・停止・失敗・照合済み異常の各 JSON、結果の `partial`、保存失敗、履歴の上下互換を確認する。
5. **GUI と公開面。** GPU 選択、機器選択、日英表示、fake smoke、窓閉じを入れる。CLI と MCP の公開面を §2 の表に合わせる。**司会側**は閉門ビルドで選択肢が出ないことと、fake で GPU の画面・操作・履歴を通せることを確認する。
6. **専用試験と実機確認。** 門を閉じたコミットで §6 を実施する。**司会側**はログの時刻を突き合わせ、四条件と終了確認を判定する。保留の間はここまでをビルド可能な状態で置く。
7. **開門と v0.7.0。** 合格した実装の定数 1 行と固定試験を更新し、MCP 文書と版の案内を合わせる。**司会側**は配布予定ビルドを通常権限で起動し、GUI から RTX 5070 の選択・短い負荷・停止・履歴を確認する。CLI からの負荷起動拒否、MCP 履歴の読み取り、PCB1 の回帰試験まで通して公開判定とする。

## 8. 司会側で確かめる未確定点

| 未確定 | 確認方法と判断 |
|---|---|
| RTX 5070 が通常の冷却で実測 83 ℃に達するか | §6 の 30 秒／2 分／5 分と監視ログで確認する。届かない場合は注入試験と実測を区別して記録し、実測要件が未達のまま開門しない。 |
| RTX 5070 の LUID と NVML の PCI 情報が現行ドライバーで一意に合うか | 負荷なしで Core の DXGI/D3DKMT と共有 NVML の結果を並べる。旧版の別名 LUID が現れても、実デバイスから引き直した LUID と PCI の対応が一意かを確認する。 |
| 1.5 秒の D3D 期限、停止後 2 秒の復帰、停止後 10 秒の観測窓が当該機で成立するか | 基準・実行・停止のタイムスタンプと時計・使用率・電力を突き合わせる。未達時はバッチ寸法、ドライバー応答、背景負荷のどこで時間を使ったかを確認し、修正後に再試験する。 |
| ハイブリッド機と同型複数枚の実機を初版前に借りられるか | 借りられれば負荷なしの照合を先に行い、選択した 1 枚のみに短時間の負荷を掛ける。用意できない場合は fixture の範囲と、RTX 5070 単機で確認した範囲を公開判定に記録する。 |

## 9. 司会の決定（2026-11-28・本文より優先）

SPEC-unify §12-5 で、GPU 負荷は公開まで司会側で決めてよいとされている（オーナー 11-20）。

1. **実温度 83 ℃は公開の条件にしない。** RTX 5070 は通常の冷却では 5 分の計算負荷で 83 ℃に届かない見込みが高く、届くまで待つと門が開かない。加熱や冷却設定の変更もしない。代わりに §6 手順 5 は、**本物の RTX 5070 に本物の負荷を掛けている最中に、判定へ渡す温度だけを 82 → 83 ℃に差し替え**、投入停止・新規許可 0・COM 解放・負荷の消失を実測で確かめる。止める経路は製品と同じで、差し替えるのは値の出どころだけ。実温度は別欄に毎秒残す。自然に 83 ℃へ届いた回があれば、それも記録する（公開判定の必須ではない）。§8 の 1 行目はこの決定で閉じる。
2. **ハイブリッド機と同型の複数枚は借りない。** fixture の範囲と RTX 5070 単機で確かめた範囲を、公開判定にそのまま書く（§8 の 4 行目）。
3. **作業の分け方（11-28 の割り当て: Sonnet 3 本まで・Opus 点検 1 回）。** C43 が §7 の 1〜2、C44 が §7 の 3。§7 の 4〜7 は次の割り当てで行う。Opus の点検は §7 の 5 が済んだところで 1 回だけ行い、実機確認（§7 の 6）の前に置く。
4. **差し替え口は試験用の組み立ての中だけに置く。** 製品の exe には、温度の値を差し替える入口を作らない。§2 と同じく、環境変数・レジストリ・起動引数でも切り替えない。`PcMieru.GpuTrial.Tests` は内部の組み立て口（InternalsVisibleTo）から組む。
5. **MCP の `get_parts_life`（area/mcp-party）とは別の枝。** 出す版は合流のときに決める（GPU の門が開く前に出すなら v0.6.1）。

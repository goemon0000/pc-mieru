# 管理者で起動する（ADMIN）

設定「常に管理者で起動する」（既定オフ・任意）と、管理者で何が増えるかの調査。下書き（2026-12-14）。
**コードを読んで言えること**と、**管理者で実際に測らないと言えないこと**を分けて書く。実測は `tools/admin-diff.ps1` で取り、「実測」欄を後で埋める。

English follows the Japanese part (see "English" below).

## 日本語

### 方針（変えていないこと）

- `app.manifest` は全 exe で `asInvoker` のまま。PCミエルは管理者を要求して起動しない。
- 昇格は `ShellExecute` の `runas` だけで起きる（Helper・NetMeter・タスク マネージャーの「新しいタスクの実行」・今回の設定）。いずれも UAC の確認が出る。
- カーネル ドライバは足さない（WinRing0・PawnIO・inpout など。`docs/SPEC-1208.md` 3.1）。管理者になってもドライバなしでは読めないものは「管理者でも読めないもの」に書く。

### 設定の使い方と注意

1. 設定ページの「常に管理者で起動する」にチェックを入れる（`gui.ini` の `admin.always=1`）。**次回の起動から**効く。
2. 通常の権限で起動すると、PCミエル自身が `runas` で同じ引数のまま開き直し、元の窓は閉じる。**起動のたびに UAC の確認が 1 回**出る。
3. UAC で「いいえ」を選ぶと、通常の権限のまま普通に開く（何も言わず、同じ起動では繰り返し出さない）。
4. 元に戻すにはチェックを外す。外せない状況（下の「罠」）では `%LOCALAPPDATA%\PCMieru\gui.ini` の `admin.always=1` を `0` にする。
5. タスク マネージャー経路（IFEO。`PCMieru.exe C:\Windows\system32\taskmgr.exe /4`）も同じ。引数は元の意味のまま渡す。すでに PCミエルの窓があるときは、先にその窓を前面へ出し（既存の動作）、出せたときは UAC も再起動もしない。

**注意**

- 管理者で開いている間は、**自動更新と、更新が途中で止まったときの回復はできない**（`InstallPlacement.Check` が `PlacementKind.Elevated`、`SwapCli.RefuseIfElevated` が `SwapExit.Elevated` を返し、回復画面は「ここでは回復できません」と言う）。設定をオンにしたままだと毎回こうなるので、更新したいときは一度オフにするか、下の一時回避で通常の権限で開く。
- **一時回避**: 通常のコマンド プロンプトで `set PCMI_ADMIN_RELAUNCH=1` のあと `PCMieru.exe` を起動すると、その 1 回は開き直さない（ループ防止の印と同じもの）。
- ループ防止の印（環境変数 `PCMI_ADMIN_RELAUNCH`）は、開き直した**子の環境にだけ**付く（呼び出しの間だけ自分の環境に置き、すぐ戻す）。印がある起動は開き直さない。
- 昇格した窓から起動するものは昇格を引き継ぐ（例: パーツぐらしの起動は `UseShellExecute=false` の `Process.Start`）。
- Explorer の再起動は、管理者として動いている間は断る（`MessageKeys.ShellElevatedRefused`）。
- `TaskManagerHandOff`（昇格した PCミエルが本物のタスク マネージャーへ渡す仕組み）とは衝突しない: 引き渡しは「昇格済み」でだけ働き、開き直した子の親は元の非昇格の PCミエル（本物の Taskmgr.exe ではない）なので、親の判定では引き渡しにならない。開き直しは引き渡しの判定のあと、既存窓の前面化のあと、mutex の前に置いた。
- スモーク／`--measure`／`--fakes` の起動は開き直さない（試験と計測のため）。
- 「別の管理者アカウントの資格情報」で昇格する構成では、環境変数が引き継がれない可能性がある。そのときも子は昇格済みなので開き直しにはならない（印が無くても `elevated` で止まる）。

### 既存の窓をどう扱うか（決めたこと）

タスク マネージャー経路は、開き直しの**前**に既存の PCミエルの窓を前面へ出す（`SiblingWindows.ActivateForTaskManager`。`SetForegroundWindow`、最小化なら復元、仮想デスクトップなら切り替え、出せなければタスクバーを点滅）。窓が見つかれば昇格・非昇格を問わずそれで終わり、UAC は出ない。理由: `SetForegroundWindow` と `ShowWindowAsync` の復元は UIPI（高い整合性レベルの窓へのメッセージ送信の遮断）の対象外と見込めるのと、見つかった窓を無視して新しい窓を増やさないため。それ以外の起動（スタートメニューなど）は今も単一インスタンスではないので、設定がオンなら昇格した窓が新しく 1 つ開く。

> コードから言えること: 前面化は `SetForegroundWindow`／`ShowWindowAsync`／`SwitchToThisWindow`／`FlashWindowEx` だけを使い、窓へメッセージを送らない。
> 実測が要ること: 非昇格の起動が昇格済みの PCミエルの窓を実際に前面へ出せるか（Windows 11 の前面化の制限・仮想デスクトップ）。下の手順 B で見る。

### 管理者で増えるもの

「コード」欄は読んで言えること。「実測」欄は表の下の「この PC での実測」にまとめた（表の実測欄は空のまま）。

| 項目 | 通常の権限 | 管理者 | コードの根拠 | 実測 |
|---|---|---|---|---|
| プロセスごとの通信量（ETW） | 「通信量を計測」を押すたびに UAC。断ると `Declined`、値は権限なし | 確認なしで計測を始められる | `NetMeterControl`（`elevate: !_isElevated()`）、`SystemNetMeterLauncher`（`runas`・1223 で断り）、`NetMeterValues`、ETW の拒否は `NetSessionDenied` | |
| ストレージの健康状態（SMART／NVMe の記録） | SATA は管理者か Helper が要る（`needsRights`）。NVMe は none/read/read+write の順に開き、拒否されたドライブは権限なし | 管理者ならそのまま読む（SATA は `IsElevated()` で直読み） | `StorageHealthReader.ReadSata`／`ReadNvme`／`NeedsHelper`、`DiskOperations`（`DiskDenied`）、「点検」のストレージ タブの「通常の権限では読めなかったディスクがあります」と「管理者で読み直す」 | |
| ほかのユーザーのプロセスの一部の値 | 一部は取れない（ユーザー画面に注記あり） | 増える可能性 | `UsersPage`（`gui.users.partial`／`gui.users.invisible.tip`） | |
| プロセスの終了・優先度・アフィニティなど | 保護されたプロセスや他ユーザーのものは `ProcessDenied`（「管理者として実行すると操作できる場合があります」）。Helper 経由は 1 操作ごとに UAC | 昇格済みなら Helper を使わず直接（UAC なし） | `ProcessOperations`・`ProcessDenied` | |
| サービスの開始・停止・再起動 | Helper 経由（1 操作ごとに UAC）。拒否は `ServiceDenied` | 直接（UAC なし） | `ServiceManager`（`_isElevated`） | |
| スタートアップの切り替え（マシン側の項目） | Helper 経由。拒否は `StartupDenied` | 直接 | `StartupManager`（`_isElevated`、`NeedsHelper`） | |
| CPU の ACPI 温度ゾーン（WMI） | 拒否は権限なし（`0x80041003`／`0x80070005`） | 読める可能性 | `CpuThermalZones`（拒否を `Denied` に写す） | |
| セキュリティ状態・一部のイベント ログ（Security ログ、起動・終了時間の記録など） | 権限なし（`Denied`／`accessDenied`） | 読める可能性 | `OsCollector`（セキュリティ状態の WMI）、`docs/SPEC-1211-DIAG.md`（Diagnostics-Performance は本機の通常権限で `denied`）、MCP の `get_windows_admin_guidance` | |
| 保護されたプロセスの詳細（`PROCESS_QUERY_LIMITED_INFORMATION` が拒否されるもの） | `Denied` | **コードだけでは差が言えない**（`SeDebugPrivilege` は使っていない。管理者でも保護プロセスは開けない場合がある） | `ProcessHandle`（`ProcessAccess.cs`） | |

#### この PC での実測（2026-12-14・`tools/admin-diff.ps1`）

Windows 11 10.0.26300、0.7.4 の `pcmi.exe`。通常の PowerShell と管理者の PowerShell で、読み取りだけの 14 コマンドを 1 回ずつ（通常 10:14:26・管理者 10:14:57）。読み取り 1,868 項目のうち、状態が違ったのは 88 項目。1 台・1 回だけの取得で、ほかの PC や別の時刻の値は測っていない。

- **権限なし → 読めた（29 項目）**: ストレージの健康状態 2 台（CSSD-S6L1TMGAX 1TB・TOSHIBA MG04ACA200E）。システム側のプロセス 7 個の詳細のうち、実行形式（architecture）・コマンドライン・効率モード・持ち主の 27 項目。
- 権限なし → 非対応（1 項目）: System プロセス（PID 4）のコマンドライン（管理者でも持たない）。
- 差があっても権限の話ではないもの（約 58 項目）: 上位プロセスの一覧は取るたびに入れ替わる（Code・svchost・DS4Windows・dwm・MsMpEng・System など）ので、その行が出た・消えた分。
- **管理者でも変わらなかった**: CPU 温度、GPU のファン回転率・制限理由・温度上限、バッテリー（この PC に無い）は両方とも「非対応」。プロセスごとの通信量は両方とも「未取得」。ただし `pcmi` はプロセスごとの通信量の計測（ETW）を走らせないので、**この比較ではプロセスごとの通信量が管理者で増えるかは測れていない**（GUI の「通信量を計測」で別に確かめる）。
- 台本が拾うのは `pcmi` の読み取りだけで、サービスやスタートアップの切り替え、プロセスの終了などの「操作」は比べていない。

**画面の表示（根拠のある項目だけ）**: 通常の権限で動いているとき、次の 2 か所に「管理者で起動すると読めます」を足す。昇格済みのときは出さない。

- プロセス画面のネットワーク列の「-」の説明と「通信量を計測」ボタンの説明（計測が許可待ちの状態: 停止中・拒否された・失敗）。
- 点検画面のストレージ タブの「通常の権限では読めなかったディスクがあります」の説明（吹き出し）。

ほかの「取得できません」（保護プロセス、位置情報の許可、センサー無し、ドライバが要るもの）には付けない。管理者で読めるという根拠が無い。

設定ページにも「管理者で起動すると増える項目」の短い一覧を出す。

### 管理者で悪くなる・できなくなるもの

| 項目 | 内容 | コードの根拠 |
|---|---|---|
| 自動更新 | 昇格した窓では適用しない | `InstallPlacement.Check`（`PlacementKind.Elevated`）、`UpdateHandOff` |
| 更新の回復 | 昇格した窓では回復しない | `SwapCli.RefuseIfElevated`、`GateRecovery`／`StartGateScreen` |
| Explorer の再起動 | 断る | `ShellActions`（`ShellElevatedRefused`） |
| 子の起動 | 昇格を引き継ぐ | `PartyLauncher`（`UseShellExecute=false`） |
| 作ったファイルの持ち主 | 管理者グループになりうる（通常の権限の起動が後で置き換えられなくなる） | `ProcessElevation` のコメント |

### 管理者でも読めない（ドライバが要る）もの

既存のコードと docs が「取得できません」としている事実だけを写す。管理者になっても変わらない（変えるにはカーネル ドライバが要り、足さない）。

- メモリの SPD タイミング、XMP／EXPO プロファイル、稼働中のタイミング・選択中のプロファイル（`docs/SPEC-1208.md` 124・125・127 行、`StaticHardwareStrings.cs` の `gui.hw.static.reason.spd`／`activeTimings`／`activeProfile`。SPD を SMBus 経由で読むにはドライバが必要）。
- CPU パッケージ／コアの温度、TjMax までの距離（Intel DTS は MSR。`docs/SPEC-1208.md` 118 行、`docs/SPEC.md` 148 行）。
- コアごとの実クロック・倍率・電力（MSR 由来。`docs/SPEC.md` 148 行「実効クロック・電力・温度は v1 では出さない（PawnIO なし）」）。
- SMBus／I²C／EC の直接読み取り、物理メモリへのアクセス（`docs/SPEC-1208.md` 102 行: 第三者カーネル ドライバは同梱もロードもしない）。
- マザーボード温度・ファン回転数など（同じ理由。ドライバ無しの公開口が無い）。

### 実測の手順（司会役）

`tools/admin-diff.ps1` は自分では昇格しない。窓を 2 つ開いて 2 回流し、比べる。

1. 通常の PowerShell: `.\tools\admin-diff.ps1 -Pcmi <pcmi.exe のパス>`（`%TEMP%\pcmi-admin-diff\capture-normal.json` ができる）
2. 管理者の PowerShell: 同じコマンド（`capture-admin.json` ができる）
3. どちらかの窓で: `.\tools\admin-diff.ps1 -Compare`（状態が変わった項目の表、両方で読めなかった項目の数、`diff.csv`）

走らせるのは読み取りだけの `pcmi hw all`・`health`・`perf`・`ps`・`services list`・`startup list`・`proc <pid>`。`check storage`（履歴を保存する）と `report -o`（ファイルを書く）は走らせない。出力はスクラッチ（`%TEMP%\pcmi-admin-diff`）だけ。

**手順 A: 設定オンで UAC が 1 回だけ出て、昇格した窓が 1 つだけ開く**

1. 通常の権限で PCミエルを起動し、設定で「常に管理者で起動する」にチェックを入れて閉じる。
2. スタートメニューなどから起動する。UAC が **1 回**出る。「はい」を選ぶ。
3. 窓が **1 つだけ**開く（元の非昇格の窓は出ない）。タスク マネージャーの詳細タブで `PCMieru.exe` が 1 つで、「昇格」列が「はい」。
4. UAC で「いいえ」を選ぶ別の試行: 通常の権限の窓が 1 つ開く。何も出ない。
5. オフに戻す: チェックを外して再起動 → UAC は出ず、昇格しない。

**手順 B: タスク マネージャー経路（IFEO）**

IFEO を設定してある状態で Ctrl+Shift+Esc。窓が 1 つ。すでに PCミエルの窓があれば、UAC も新しい窓も出ず、既存の窓が前に出る（出ないときはタスクバーが点滅する）。

## English

### What this is

The optional setting "Always start as administrator" (default off) and the survey of what administrator rights add. A draft (2026-12-14). What the code says is kept apart from what only a measurement as administrator can show; the person with the machine fills in the "Measured" column using `tools/admin-diff.ps1`.

### Unchanged

- Every exe keeps `requestedExecutionLevel asInvoker`. PC Mieru never asks for administrator rights at start.
- Elevation happens only through ShellExecute `runas` (the Helper, the network meter, "Run new task", and now this setting), each with a UAC prompt.
- No kernel driver is added (WinRing0, PawnIO, inpout; `docs/SPEC-1208.md` 3.1). What a driver would be needed for stays unreadable even as administrator (see below).

### Using the setting, and cautions

1. Tick "Always start as administrator" on the Settings page (`admin.always=1` in `gui.ini`). It takes effect from the **next start**.
2. A start with normal rights then opens the same program again with `runas`, with the same arguments, and the first copy ends. Windows asks (UAC) **once per start**.
3. If you answer No at the prompt, the app opens with normal rights, without a word and without asking again in that start.
4. Untick to go back. If you cannot (see the trap below), set `admin.always=0` in `%LOCALAPPDATA%\PCMieru\gui.ini`.
5. The task-manager route (IFEO, `PCMieru.exe C:\Windows\system32\taskmgr.exe /4`) is the same, and its arguments are passed on unchanged. When a PC Mieru window is already open, it is brought to the front first (as it already was), and then there is no prompt and no relaunch.

**Cautions**

- While it runs as administrator, **automatic update and the recovery of an interrupted update are not available** (`InstallPlacement.Check` returns `PlacementKind.Elevated`; `SwapCli.RefuseIfElevated` returns `SwapExit.Elevated`; the recovery screen says it cannot recover here). With the setting left on this is every start: turn it off to update, or use the one-time escape below.
- **One-time escape**: in an ordinary command prompt run `set PCMI_ADMIN_RELAUNCH=1` and then `PCMieru.exe`; that start does not relaunch (it is the loop-guard mark itself).
- The loop-guard mark (environment variable `PCMI_ADMIN_RELAUNCH`) is placed in the **child's environment only** (set for the duration of the call and put back at once). A start that finds the mark never relaunches.
- What an elevated window starts is elevated too (for example Parts Life is started with `Process.Start(UseShellExecute=false)`).
- Restarting Explorer is refused while running as administrator (`MessageKeys.ShellElevatedRefused`).
- No clash with `TaskManagerHandOff` (an elevated PC Mieru handing over to the real Task Manager): the hand-off works only when already elevated, and the relaunched child's parent is the original non-elevated PC Mieru, not the real Taskmgr.exe, so the parent check does not trigger a hand-off. The relaunch sits after the hand-off check, after the bring-forward of an existing task-manager window, and before the start-up mutex.
- Smoke, `--measure` and `--fakes` starts never relaunch (tests and measurements).
- If a different administrator account's credentials are used to elevate, the environment may not be inherited. The child is elevated in that case anyway, so it does not relaunch (it stops on "elevated", not on the mark).

### The existing window (decision)

The task-manager route brings an existing PC Mieru window forward **before** any relaunch (`SiblingWindows.ActivateForTaskManager`: `SetForegroundWindow`, restore if minimised, switch desktop if cloaked, flash the taskbar button if the system refuses). If a window is found, elevated or not, that ends the start and no prompt is shown. Reason: those calls send no window messages and so are not expected to be stopped by UIPI, and a found window should not be ignored in favour of a new one. Every other start is not single-instance today and is left that way: with the setting on, one new elevated window opens.

> From the code: bringing forward uses only `SetForegroundWindow`, `ShowWindowAsync`, `SwitchToThisWindow` and `FlashWindowEx`; it sends no messages to the window.
> Needs a measurement: whether a non-elevated start really brings an elevated PC Mieru window to the front (Windows 11 foreground rules, virtual desktops). See procedure B below.

### What administrator rights add

"Code" is what reading the code says. The measurements are in "Measured on this PC" below the table (the Measured column of the table stays empty).

| Item | Normal rights | Administrator | Code evidence | Measured |
|---|---|---|---|---|
| Per-process network traffic (ETW) | A UAC prompt each time you press Measure network; No gives `Declined` and the values are denied | Starts without a prompt | `NetMeterControl` (`elevate: !_isElevated()`), `SystemNetMeterLauncher` (`runas`, 1223 = declined), `NetMeterValues`, `NetSessionDenied` | |
| Storage health (SMART / NVMe log) | SATA needs administrator or the Helper (`needsRights`); NVMe tries none/read/read+write and a refused drive is denied | Read directly (SATA reads straight when `IsElevated()`) | `StorageHealthReader.ReadSata`/`ReadNvme`/`NeedsHelper`, `DiskOperations` (`DiskDenied`), the Checks storage tab ("Some disks could not be read with normal rights", "Read again as administrator") | |
| Part of other users' processes | Some values are missing (the Users page says so) | May increase | `UsersPage` (`gui.users.partial`, `gui.users.invisible.tip`) | |
| End, priority, affinity of processes | Protected or other users' processes give `ProcessDenied` ("Running as administrator may allow it"); the Helper path costs a UAC prompt per action | Done directly, no prompt | `ProcessOperations`, `ProcessDenied` | |
| Start/stop/restart services | Through the Helper (a prompt per action); refusal is `ServiceDenied` | Directly | `ServiceManager` (`_isElevated`) | |
| Startup switch (machine-side items) | Through the Helper; refusal is `StartupDenied` | Directly | `StartupManager` (`_isElevated`, `NeedsHelper`) | |
| CPU ACPI thermal zones (WMI) | Refusal is denied (`0x80041003`/`0x80070005`) | May be readable | `CpuThermalZones` | |
| Security state, some event logs (Security log, boot/shutdown records) | Denied (`Denied`/`accessDenied`) | May be readable | `OsCollector`, `docs/SPEC-1211-DIAG.md` (Diagnostics-Performance is `denied` under normal rights on the developer machine), MCP `get_windows_admin_guidance` | |
| Details of protected processes (where `PROCESS_QUERY_LIMITED_INFORMATION` is refused) | `Denied` | **The code alone does not show a difference** (no `SeDebugPrivilege` is used; protected processes may stay closed even to administrators) | `ProcessHandle` (`ProcessAccess.cs`) | |

#### Measured on this PC (2026-12-14, `tools/admin-diff.ps1`)

Windows 11 10.0.26300, `pcmi.exe` of 0.7.4. Fourteen read-only commands, once in a normal PowerShell and once in an administrator PowerShell (normal 10:14:26, administrator 10:14:57). Of 1,868 readings, 88 had a different status. One machine, one capture each; other PCs and other times were not measured.

- **No rights -> readable (29 readings)**: storage health of 2 drives (CSSD-S6L1TMGAX 1TB, TOSHIBA MG04ACA200E); 27 readings (architecture, command line, efficiency mode, owner) in the details of 7 system-side processes.
- No rights -> unsupported (1 reading): the command line of the System process (PID 4), which it does not have even as administrator.
- Differences that are not about rights (about 58 readings): the list of top processes changes each time it is taken (Code, svchost, DS4Windows, dwm, MsMpEng, System, ...), so those rows appeared or disappeared.
- **Unchanged as administrator**: CPU temperature, GPU fan percent, limit reasons and temperature limit, and the battery (this PC has none) are "unsupported" in both. Per-process network traffic is "not collected" in both. But `pcmi` does not run the per-process network meter (ETW), so **this comparison did not measure whether administrator rights add per-process network traffic** (check it separately with "Measure traffic" in the GUI).
- The script only picks up the reads of `pcmi`; operations (switching a service or startup item, ending a process) were not compared.

**What the screen shows (only where there is evidence)**: when running with normal rights, "Readable when started as administrator" is added in two places, and never when elevated:

- The Processes page: the tooltip of the "-" in the network columns and the tooltip of the Measure network button, in the states that wait for the user's permission (off, declined, failed).
- The Checks page, storage tab: the tooltip of the notice "Some disks could not be read with normal rights".

It is not added to other "not available" reasons (protected processes, location permission, a missing sensor, anything that needs a driver): there is no evidence that administrator rights would read them. The Settings page also lists what administrator rights add, in short.

### What gets worse or stops under administrator

| Item | What happens | Code evidence |
|---|---|---|
| Automatic update | Not applied in an elevated window | `InstallPlacement.Check` (`PlacementKind.Elevated`), `UpdateHandOff` |
| Update recovery | Not done in an elevated window | `SwapCli.RefuseIfElevated`, `GateRecovery`/`StartGateScreen` |
| Explorer restart | Refused | `ShellActions` (`ShellElevatedRefused`) |
| Child programs | Inherit elevation | `PartyLauncher` (`UseShellExecute=false`) |
| Owner of files written | May be the Administrators group (a later normal-rights start cannot replace them) | comment of `ProcessElevation` |

### Not readable even as administrator (a driver is needed)

Only facts that existing code and docs already state. Administrator rights do not change them; a kernel driver would, and none is added.

- Memory SPD timings, XMP/EXPO profiles, live timings and the selected profile (`docs/SPEC-1208.md` lines 124, 125, 127; `StaticHardwareStrings.cs` `gui.hw.static.reason.spd`/`activeTimings`/`activeProfile`; reading SPD over SMBus needs a driver).
- CPU package/core temperature and the distance to TjMax (Intel DTS is an MSR; `docs/SPEC-1208.md` line 118, `docs/SPEC.md` line 148).
- Per-core live clock, multiplier and power (MSR based; `docs/SPEC.md` line 148: "effective clock, power and temperature are not shown in v1 (no PawnIO)").
- Direct SMBus/I2C/EC reads and physical memory access (`docs/SPEC-1208.md` line 102: no third-party kernel driver is bundled or loaded).
- Motherboard temperatures and fan speeds (same reason: no public driver-free interface).

### Measuring (for the person with the machine)

`tools/admin-diff.ps1` never elevates itself. Open two windows, run it twice, then compare.

1. Normal PowerShell: `.\tools\admin-diff.ps1 -Pcmi <path of pcmi.exe>` (makes `%TEMP%\pcmi-admin-diff\capture-normal.json`).
2. Administrator PowerShell: the same command (makes `capture-admin.json`).
3. Either window: `.\tools\admin-diff.ps1 -Compare` (a table of readings whose status changed, the number not ok in both, and `diff.csv`).

It runs read-only commands only: `pcmi hw all`, `health`, `perf`, `ps`, `services list`, `startup list` and `proc <pid>`. It does not run `check storage` (it saves a history entry) or `report -o` (it writes a file). Output goes only to scratch (`%TEMP%\pcmi-admin-diff`).

**Procedure A: with the setting on, one UAC prompt and exactly one elevated window**

1. With normal rights, start PC Mieru, tick "Always start as administrator" in Settings and close it.
2. Start it again from the Start menu. UAC appears **once**. Answer Yes.
3. **One** window opens (no non-elevated window). In Task Manager's Details tab there is one `PCMieru.exe` and its Elevated column says Yes.
4. Try again answering No: one window with normal rights opens, with no message.
5. Back to off: untick and restart. No prompt, not elevated.

**Procedure B: the task-manager route (IFEO)**

With IFEO set, press Ctrl+Shift+Esc. One window. If a PC Mieru window is already open, there is no prompt and no new window: the existing one comes to the front (or its taskbar button flashes).

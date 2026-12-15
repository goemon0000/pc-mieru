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
4. 元に戻すにはチェックを外す。外せない状況（下の「罠」）では `%LOCALAPPDATA%\PCMieru\gui.ini` の `admin.always=1` を `0` にする（その `gui.ini` は、**起動したユーザー**のもの。下の「罠」の gui.ini の項）。
5. タスク マネージャー経路（IFEO。`PCMieru.exe C:\Windows\system32\taskmgr.exe /4`）も同じ。引数は元の意味のまま渡す。すでに PCミエルの窓があるときは、先にその窓を前面へ出し（既存の動作）、出せたときは UAC も再起動もしない。

**注意**

- 管理者で開いている間は、**自動更新と、更新が途中で止まったときの回復はできない**（`InstallPlacement.Check` が `PlacementKind.Elevated`、`SwapCli.RefuseIfElevated` が `SwapExit.Elevated` を返し、回復画面は「ここでは回復できません」と言う）。設定をオンにしたままだと毎回こうなるので、更新したいときは一度オフにするか、下の一時回避で通常の権限で開く。
- **一時回避**: 通常のコマンド プロンプトで `set PCMI_ADMIN_RELAUNCH=1` のあと `PCMieru.exe` を起動すると、その 1 回は開き直さない（ループ防止の印と同じもの）。
- **ループ防止の主役は「すでに昇格しているか」の判定**（昇格した窓は開き直さない）。これは印が子に届かなくても働く（AIS/Appinfo の昇格や別の管理者アカウントでは、子の環境が作り直されて環境変数が届かないことがある）。補助が 2 つ: ① 環境変数 `PCMI_ADMIN_RELAUNCH`（呼び出しの間だけ自分の環境に置き、すぐ戻す。子が引き継げば効く）② 時刻つきの印ファイル `%LOCALAPPDATA%\PCMieru\admin-relaunch.txt`（開き直しを頼む直前に書き、30 秒だけ有効。昇格した子が起動時に消す。UAC で「いいえ」・失敗のときは自分で消す）。どちらかがある通常権限の起動は開き直さない。環境変数と印ファイルは、あくまで補助。
- **昇格の引き継ぎ**: 昇格した窓から起動するものは昇格を引き継ぐ。コードから言えるもの: パーツぐらしの起動（`UseShellExecute=false` の `Process.Start`）、SensorHost（`SensorProcess.StartCore`、`UseShellExecute=false`）、「新しいタスクの実行」（`TaskLauncher`。管理者の欄にチェックが無くても `ShellExecute` で、起動した側の権限を引き継ぐ）。Web を開く操作（`ShellActions` の `UseShellExecute=true`）は、既定のブラウザが昇格して開くかどうかを**確認していない**。
- Explorer の再起動は、管理者として動いている間は断る（`MessageKeys.ShellElevatedRefused`）。
- `TaskManagerHandOff`（昇格した PCミエルが本物のタスク マネージャーへ渡す仕組み）とは衝突しない: 引き渡しは「昇格済み」でだけ働き、開き直した子の親は元の非昇格の PCミエル（本物の Taskmgr.exe ではない）なので、親の判定では引き渡しにならない。開き直しは引き渡しの判定のあと、既存窓の前面化のあと、mutex の前に置いた。
- スモーク／`--measure`／`--fakes` の起動は開き直さない（試験と計測のため）。
- 「別の管理者アカウントの資格情報」で昇格する構成では、環境変数が引き継がれない・`%LOCALAPPDATA%` が別になる。それでも子は昇格済みなので開き直しにはならない（印が無くても「昇格済み」で止まる）。ただし子は別のユーザーとして動くので、設定・履歴はそのユーザーのもの（下の「罠」）。
- **IFEO 経路の昇格**: タスク マネージャーを IFEO で PCミエルに差し替えている場合、本物の Taskmgr.exe が自分を昇格して起こすと、その起動が差し替えられて PCミエルが昇格・親が Taskmgr.exe で動く（これは今までどおり `TaskManagerHandOff` が本物のタスク マネージャーへ渡す）。今回の設定は、その手前の「通常の権限で始まった PCミエル」だけを開き直す。ボタンで本物の Taskmgr を起こすとき、昇格済みなら引き渡しの印（`taskmgr-handoff.txt`）は書かない（書くと、その後の別の起動を引き渡してしまう）。

### 管理者で開いたままの更新（0.8.1・更新ボタンの昇格経路）

昇格した窓の更新は、**昇格したプロセスが更新を行わない**形にした。昇格した窓で「更新」を押すと、この窓は自分では確認も取得も入れ替えもせず、**エクスプローラー経由で通常の権限の自分自身を起動**し（COM。`UnelevatedStart.cs`。昇格した窓が自分の子として起動すると昇格を引き継ぐので、デスクトップのシェルに起動を頼む）、起動した補助（`PCMieru.exe --update-now <この窓のpid>`）が、この窓が閉じるのを待ってから、通常の窓の「更新」ボタンと同じ手順（確認→取得→引き渡し。`user` 付き）を行う。**更新のために昇格したプロセスが新たに書く物・実行する物は無い**（確認・取得・stage・引き渡し・入れ替えは昇格したプロセスでは行わない）。`I\PCMieru.exe` を自分では起動しない（起動するのはエクスプローラーだけで、整合性レベルは中）。ただし、昇格した窓が更新とは別に**今までしている動作**は変えていない: 閉じるときの `gui.ini` の保存、確認（`CheckAsync`）による `state.json`・`check.lock` の書き込みと `state.json` の読み取り。このほか「更新」を押したときは、窓を閉じる**前**に、インストール先のファイルを持っている他のプロセスを読む（Restart Manager。Restart Manager のセッション（HKCU の一時キー）の他は読むだけ。インストール先に試験ファイルを作る「書き込めるか」の確認は、昇格した窓では行わない。持っていれば、読めないときも、閉じずに文を出す）。ランナーの「昇格していれば入れ替えない」拒否（`SwapExit.Elevated`）と、昇格した窓の取得・引き渡しの拒否は、そのままにしてある。

- **エクスプローラーに頼めなかったとき**: シェルが無い・届かない・失敗した・15 秒で答えなかったときは、何も閉じず、更新も入れ替えも起きない。頼み始める前に 15 秒が過ぎれば、そのあとで起動を頼むことはしない。頼み始めたあとは最長 30 秒待つ（それでも終わらなければ「できなかった」と言う）。遅れて補助が起動しても、補助は親が閉じるまで 60 秒待ち、閉じなければ何も更新せず終わる（この窓は閉じていないので、二つ目の窓は出ない）。更新ページに「管理者として開いているため、ふつうの権限で更新を始めようとしましたが、できませんでした。PCミエルを閉じて、ふつうの権限で開き直してから「更新」を押してください。…」の文（`gui.update.now.elevatednoshell`）を出す。
- **補助が通常の権限でないと分かったとき**（シェル自体が昇格している構成）: 補助は何も確認せず、`state.json` にも何も書かず、この窓（親）が閉じるのを待ってから（上限は 60 秒。待ち切れなくても従来どおり）通常どおり窓を開く。ただし開いた窓へ `elevatednoshell` の文を**メモリの中だけ**で渡し、更新ページに出す（次の「更新」の押下で消える。どこにも書かない）。
- **窓が閉じない・補助が途中で止まったとき**: 補助は、この窓が 60 秒以内に閉じなければ、小さな窓に「管理者として開いている PCミエルが閉じきらなかったため、更新しませんでした…」（`gui.update.helper.parentopen`）を数秒出す。そのあとで窓が閉じていれば通常どおり起動し、まだ開いていれば理由を `state.json` に 1 つ残して終わる（二つ目の窓は出さない。その文は、まだ開いている昇格した窓の更新ページにも出る）。待っている最中の取り消しは更新をやめるだけで、補助はこの窓が閉じるのをそのまま待ち、閉じたら通常どおり起動する（PCミエルが何も開かないまま終わらない）。途中で断られた・失敗した理由は `state.json` に 1 つだけ残り、次に通常の権限で開いたときの更新ページに文として出る（次の「更新」の押下か、その版が入ったときに消える）。
- **補助に渡される番号は、ただの番号**: 補助は `--update-now <pid>` の `pid` を信用して待つが、確かめられるのは「その番号の生きているプロセスの実行ファイルが自分と同じか」だけ。別のプログラムの番号なら、待たず、更新もせず、通常どおり起動する（`NotParent`。理由の文は一般の失敗）。存在しない番号（`OpenProcess` が 87）は、正当な早い終了と区別できないので「もう終わっている」として先へ進む。**同じユーザーのプロセスは `--update-now` を直接起動できる**ので、偽の番号で同意の待ちを飛ばすことはできる。その場合は「本人が押した」更新として動く。権限は上がらない（補助は同じユーザーの通常の権限で動き、入れ替えはランナーが従来どおり検証済みの公式リリースの sha256 と manifest だけを対象にする）。同じユーザーは `gui.ini` も書けるので、これは新しい穴ではなく、設定を書ける者ができることの範囲に収まる。
- 補助の小さな窓には、待っている・確認・取得・検証・入れ替え中の文が出る。取得の途中まではキャンセルできる。引き渡しに入ってからは取り消せない。
- **起動時の自動の入れ替え**: 設定が「自動」で、取得済みの新しい版があるときは、通常の権限で起動した PCミエルが、窓を開く**前**に引き渡す（`Program.Main` の `AdminRelaunch.RunAtStart` の前。小さな窓に「新しい版 X に入れ替えています…」を出す）。昇格済みの起動・スモーク・`--measure`・`--fakes`・タスク マネージャー経路・補助から落ちてきた起動では行わない。ほかの PCミエルや別のプログラムがインストール先のファイルを持っているとき、待ちの時間（1 時間・6 時間）の最中、引き渡しが断られたとき・遅いとき・例外のときは、通常どおり起動する（断られた理由は更新ページに出る）。

### 罠（はまりやすい点）

- **設定をオンのままにすると、毎回昇格した窓になる**。自動更新と更新の回復ができなくなる。更新するときはオフにするか、一時回避（`set PCMI_ADMIN_RELAUNCH=1`）で通常の権限で開く。
- **`admin.always=1` の PC は、0.8.0 から 0.8.1 へは自動では更新されない**。0.8.0 にはこの起動時の引き渡しも補助も無く、0.8.0 は毎回昇格して開き直す（昇格した窓は入れ替えを頼まれても断る）ので、自動の入れ替えが働かない。**一度だけ**、設定をオフにするか `set PCMI_ADMIN_RELAUNCH=1` で通常の権限で開いて更新するか、手で 0.8.1 を入れる。0.8.1 に入ってからは、管理者で開いたままでも「更新」ボタンが上の経路で更新する。
- **`gui.ini` は起動したユーザーのもの**（`%LOCALAPPDATA%\PCMieru\gui.ini`）。標準ユーザーが別の管理者アカウントの資格情報で昇格すると、昇格した窓は**その管理者ユーザー**の `gui.ini`・履歴・設定を使う。標準ユーザー側でオンにした設定は、その管理者側には無い（既定はオフ）ので、昇格した窓の設定ページは別のユーザーの状態を見せる。設定をオフに戻すときは、どのユーザーの `gui.ini` かを確かめてから `admin.always=0` にする。
- **二重に起動すると UAC が 2 回出ることがある**: 最初の UAC に答える前に 2 度目を起動しても、30 秒以内なら 2 度目は印ファイルを見て開き直さず、通常の権限の窓になる（UAC は 1 回）。30 秒を過ぎても答えていなければ、2 度目も UAC を出す。直さない（仕様）。
- **昇格済みの既存の窓への前面化は未確認**: 非昇格の起動が、昇格済みの PCミエルの窓を前面へ出せるかは、実機で確かめていない（下の手順 B）。
- 管理者で作ったファイルの持ち主が管理者グループになり、あとで通常の権限の起動が置き換えられないことがある。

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

#### プロセスごとの通信量の測定（2026-12-14・0.7.5・GUI の「通信量を計測」）

上の比較では測れなかった、プロセスごとの通信量（ETW）を、別に測った。この PC（Windows 11・1 台）で、同じ通信を繰り返す 1 つのプロセス（`powershell.exe` を別名にした写し）について、通常の権限の窓と管理者の窓のそれぞれで、プロセス画面の「通信量を計測」を押して約 30 秒見た。各 1 回。

- どちらの窓でも計測は始まり、そのプロセスの行に値が出た。測った範囲では、値に差は見られなかった（どちらも約 25 kbps 前後。管理者側で 1 回だけ 46 kbps の読みがあり、外れ値として扱った）。
- 通常の権限の窓では、計測が管理者の NetMeter を起こした。この PC は確認なしで昇格する設定なので、UAC の画面そのものは見ていない。管理者の窓では、起こす手順なしに計測が始まった。コードの読みとも合う（管理者だと UAC が出ない）。
- 測っていないこと: ほかのユーザーやシステム側のプロセスの通信量、ほかの PC、ほかの種類の通信、UAC の画面と「いいえ」。1 台・1 種類のプロセスの結果なので、「管理者で通信量が増えない」とは言い切らない。

**画面の表示（根拠のある項目だけ）**: 通常の権限で動いているとき、次の 2 か所に管理者で起動することの説明を足す（言い方は場所ごとに違う。通信量は「確認が出なくなる」、ディスクは「読める場合がある」）。昇格済みのときは出さない。

- プロセス画面のネットワーク列の「-」の説明と「通信量を計測」ボタンの説明（計測が許可待ちの状態: 停止中・拒否された）。文言は「管理者で起動すると、計測のたびの Windows の確認（UAC）が出なくなります」。**確認が出なくなるだけ**で、読める項目が増えるとは言っていない。計測の開始に失敗した状態（`Failed`）は、原因が権限とは言えないので出さない。
- 点検画面のストレージ タブの「通常の権限では読めなかったディスクがあります」の説明（吹き出し）。文言は「管理者で起動すると読める場合があります」（断定しない）。

ほかの「取得できません」（保護プロセス、位置情報の許可、センサー無し、ドライバが要るもの）には付けない。管理者で読めるという根拠が無い。

設定ページにも「管理者で起動すると増える項目」の短い一覧を出す。その中の「ドライバが要るもの」は、メモリのタイミングと CPU パッケージ・コアの温度（MSR）のこと。上の表の CPU の ACPI 温度ゾーン（WMI）は別の読み方で、管理者で読める可能性がある（実測では CPU 温度は管理者でも「非対応」だった）。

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
4. **しばらく（1 分ほど）待つ**: 2 つ目の UAC は出ず、窓も増えない（昇格した窓が 1 つだけ開き、UAC が繰り返し出ない。ループ防止の確認）。
5. UAC で「いいえ」を選ぶ別の試行: 通常の権限の窓が 1 つ開く。何も出ない。そのあと 1 分ほど待って、UAC が出ない・窓が増えないことも見る。
6. オフに戻す: チェックを外して再起動 → UAC は出ず、昇格しない。

**手順 B: タスク マネージャー経路（IFEO）**

IFEO を設定してある状態で Ctrl+Shift+Esc。窓が 1 つ。すでに PCミエルの窓があれば、UAC も新しい窓も出ず、既存の窓が前に出る（出ないときはタスクバーが点滅する）。

**手順 C: 管理者の窓からの更新・起動時の入れ替え（0.8.1・未実施）**

実機でまだ流していない。専用の PC（または戻せる状態）で、0.8.1 を入れた PCミエルと、それより新しい版が出ている状態で行う。毎回、前後に読み取り専用の `.\tools\update-elev-trial.ps1`（昇格しない・何も書かない）を通常の PowerShell で流し、出力を残す。

1. **管理者の窓から更新**: 設定の「更新の確認」を通知か自動にし、「常に管理者で起動する」をオンにして起動（UAC は「はい」）。更新ページで「更新」を押す。期待: 小さな窓（待っている→確認→取得→検証→入れ替え中）が出て、管理者の窓が閉じ、新しい版が**通常の権限**（スクリプトの token が normal）で開く。管理者のプロセスが `I\PCMieru.exe` の親になっていないこと（補助の親は explorer.exe）。
2. **エクスプローラーに頼めない**: エクスプローラーを終了した状態（タスク マネージャーの新しいタスクで再起動できるようにしておく）で、管理者の窓から「更新」。期待: 何も閉じず、`elevatednoshell` の文が出て、更新も入れ替えも起きない。
3. **補助の取り消し**: 1 の途中の取得中に小さな窓の取り消しを押す。期待: 通常の窓が開き、更新は入らない。引き渡しに入ってからは取り消しが効かない。
4. **起動時の自動の入れ替え**: 設定を「自動」にして、取得済みの新しい版がある状態で通常の権限で起動。期待: 窓が開く前に「新しい版 X に入れ替えています…」が出て、新しい版で開く。ほかの PCミエルが開いている・録画中のときは普段どおり起動し、更新ページに理由が出る。
5. **0.8.0 は更新されない**: `admin.always=1` の 0.8.0 は 0.8.1 へ自動では上がらない（上の「罠」）。確認だけで、手で入れる。
6. 各段で `state.json` の `LastUserUpdateRefusal` が、断られたときだけ入り、次の「更新」の押下か、その版の導入で消えること。

昇格したプロセスが更新のために新たに書く物・実行する物が無いことは、コードの読みと上の観察（プロセスの親・token）でだけ見る（昇格した窓が元から行う `gui.ini` の保存・`state.json`／`check.lock` の書き込みは、この確認の対象外）。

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
4. Untick to go back. If you cannot (see "Traps" below), set `admin.always=0` in `%LOCALAPPDATA%\PCMieru\gui.ini` (the `gui.ini` of the **user who started it**; see the gui.ini item under "Traps").
5. The task-manager route (IFEO, `PCMieru.exe C:\Windows\system32\taskmgr.exe /4`) is the same, and its arguments are passed on unchanged. When a PC Mieru window is already open, it is brought to the front first (as it already was), and then there is no prompt and no relaunch.

**Cautions**

- While it runs as administrator, **automatic update and the recovery of an interrupted update are not available** (`InstallPlacement.Check` returns `PlacementKind.Elevated`; `SwapCli.RefuseIfElevated` returns `SwapExit.Elevated`; the recovery screen says it cannot recover here). With the setting left on this is every start: turn it off to update, or use the one-time escape below.
- **One-time escape**: in an ordinary command prompt run `set PCMI_ADMIN_RELAUNCH=1` and then `PCMieru.exe`; that start does not relaunch (it is the loop-guard mark itself).
- **The main loop guard is "is this process already elevated?"** (an elevated window never relaunches). It works even if no mark reaches the child (an AIS/Appinfo elevation or another administrator account may rebuild the child's environment, and then an environment variable does not arrive). Two helpers stand beside it: (1) the environment variable `PCMI_ADMIN_RELAUNCH` (set around the start call and put back at once; it works if the child inherits it); (2) a time-stamped marker file `%LOCALAPPDATA%\PCMieru\admin-relaunch.txt` (written right before the elevated copy is asked for, valid for 30 seconds only, removed by the elevated child when it starts, and by the parent itself if the prompt is refused or the start fails). A start with normal rights that finds either one does not relaunch. The variable and the file are helpers only.
- **Elevation is inherited**: what an elevated window starts is elevated too. From the code: Parts Life (`Process.Start`, `UseShellExecute=false`), SensorHost (`SensorProcess.StartCore`, `UseShellExecute=false`) and "Run new task" (`TaskLauncher`: with the administrator box unticked it is a plain `ShellExecute` and takes the token of whoever starts it). Opening a web page (`ShellActions`, `UseShellExecute=true`): whether the default browser then opens elevated has **not been checked**.
- Restarting Explorer is refused while running as administrator (`MessageKeys.ShellElevatedRefused`).
- No clash with `TaskManagerHandOff` (an elevated PC Mieru handing over to the real Task Manager): the hand-off works only when already elevated, and the relaunched child's parent is the original non-elevated PC Mieru, not the real Taskmgr.exe, so the parent check does not trigger a hand-off. The relaunch sits after the hand-off check, after the bring-forward of an existing task-manager window, and before the start-up mutex.
- Smoke, `--measure` and `--fakes` starts never relaunch (tests and measurements).
- If a different administrator account's credentials are used to elevate, the environment may not be inherited and `%LOCALAPPDATA%` is another one. The child is elevated in that case anyway, so it does not relaunch (it stops on "elevated", not on a mark). But it then runs as that other user, with that user's settings and history (see "Traps").
- **Elevation through the IFEO route**: when Task Manager is replaced by PC Mieru through IFEO and the real Taskmgr.exe elevates itself, that start is hijacked and PC Mieru runs elevated with Taskmgr.exe as its parent (`TaskManagerHandOff` hands it to the real Task Manager, as before). This setting relaunches only the step before: a PC Mieru that began with normal rights. When the button starts the real Taskmgr while already elevated, it does not write the hand-off marker (`taskmgr-handoff.txt`), because that marker would hand off a later, unrelated start.

### Updating from an administrator window (0.8.1, the elevated route of the Update button)

An elevated window does not do the update itself. Pressing Update in an elevated window makes **no check, no download and no swap in that process**: it asks **explorer to start a non-elevated copy of the program** (COM, `UnelevatedStart.cs`; a child started by an elevated window inherits the elevation, so the desktop shell is asked to start it), and that helper (`PCMieru.exe --update-now <pid of this window>`) waits for this window to end and then does what the Update button of a normal window does (check, stage, hand-off with `user`). **Nothing new is written or run by the elevated process for the update** (check, stage, hand-off and swap are not done in an elevated process), and it never starts `I\PCMieru.exe` itself (only explorer does, at medium integrity). What an elevated window already did apart from updating is unchanged: it saves `gui.ini` on close, its check (`CheckAsync`) writes `state.json` and `check.lock` and reads `state.json`. In addition, when Update is pressed it reads which other processes hold files of the install (Restart Manager; apart from the Restart Manager session, a temporary HKCU key, it only reads; the "can it be written" check that creates a probe file in the install is not done in an elevated window) **before** closing the window, and says so without closing if one does or if the holders cannot be read. The runner's own "no swap when elevated" refusal (`SwapExit.Elevated`) and the refusal of an elevated window to stage or hand off are unchanged.

- **If explorer could not be asked** (no shell, not reachable, an error, no answer within 15 seconds): nothing is closed and nothing is updated or swapped. If the 15 seconds pass before the request has begun, it is not made later. Once begun, it is waited for at most 30 seconds in all (then it is reported as not made). A helper that starts late anyway waits up to 60 seconds for this window to end and, if it has not, ends without updating anything (this window is still open, so no second window appears). The update page says "PC Mieru is open as administrator and could not start the update with normal rights. Close PC Mieru, open it again without administrator rights and press Update. ..." (`gui.update.now.elevatednoshell`).
- **If the helper finds it is itself elevated** (the shell is elevated too): it checks nothing, writes nothing to `state.json` and opens a normal window after waiting for the window that asked to end (up to 60 seconds; not waited out, as before). It hands the `elevatednoshell` sentence to that window **in memory only**, and the update page shows it (it goes with the next press of Update; it is written nowhere).
- **If the window does not close, or the helper stops half way**: if this window has not ended within 60 seconds, the small window says "Not updated because the PC Mieru that is open as administrator did not close..." (`gui.update.helper.parentopen`) for a few seconds. If the window has closed by then, the start goes on as a normal one; if it is still open, one reason is kept in `state.json` and the helper ends (no second window; the sentence is also shown on the update page of the window that is still open). A cancel while waiting only gives up the update: the helper still waits for this window to close and then starts normally (PC Mieru is never left with nothing open). The reason for a refusal or a failure is kept as one sentence in `state.json` and shown on the update page the next time PC Mieru starts with normal rights (it goes with the next press of Update, or when that version is installed).
- **The number given to the helper is only a number**: the helper trusts the `pid` of `--update-now <pid>` to wait for, and can check only that the live process under that number runs the same program file as itself. If it is another program, the helper neither waits nor updates, and starts normally (`NotParent`; the sentence is the general failure). A number that is no process (`OpenProcess` answers 87) cannot be told from a legitimate quick exit, so it counts as "already ended". **A process of the same user can start `--update-now` directly**, so a made-up number can skip the wait for this window; the update then runs as one "the person pressed". It gains no rights (the helper runs with the same user's normal rights, and the swap, as before, takes only the verified official release by its sha256 and manifest). The same user can also write `gui.ini`, so this is not a new hole: it stays inside what someone able to write the settings can already do.
- The helper's small window shows waiting, checking, downloading, verifying and switching. It can be cancelled until the hand-off starts, not after.
- **Start-up apply**: with the mode on Automatic and a newer version already staged, a PC Mieru started with normal rights hands it over **before** its window opens (in `Program.Main`, before `AdminRelaunch.RunAtStart`; a small window says "Switching to version X..."). It does not run for an already elevated start, smoke, `--measure`, `--fakes`, the task-manager route, or a start that fell through from the helper. When another PC Mieru or another program holds a file of the install, during the waits after a failed attempt (1 h, 6 h), or when the hand-off is refused, slow or throws, the start is a normal one (the reason of a refusal is shown on the update page).

### Traps

- **With the setting left on, every start is an elevated window**, so automatic update and update recovery stop working. To update, turn it off, or open once with normal rights through the one-time escape (`set PCMI_ADMIN_RELAUNCH=1`).
- **A PC with `admin.always=1` does not update from 0.8.0 to 0.8.1 by itself.** 0.8.0 has neither the start-up hand-off nor the helper, and relaunches elevated every time (an elevated window refuses to swap), so automatic swapping never happens. Once, turn the setting off or open with normal rights (`set PCMI_ADMIN_RELAUNCH=1`) and update, or install 0.8.1 by hand. From 0.8.1 on, the Update button updates through the route above even when opened as administrator.
- **`gui.ini` belongs to the user who started the program** (`%LOCALAPPDATA%\PCMieru\gui.ini`). When a standard user elevates with another administrator account's credentials, the elevated window uses **that administrator's** `gui.ini`, history and settings. The option ticked on the standard user's side is not there (the default is off), so the elevated window's Settings page shows another user's state. Check whose `gui.ini` it is before setting `admin.always=0`.
- **Starting twice can bring up two UAC prompts**: if a second start comes before the first prompt is answered, it sees the marker file and, within 30 seconds, opens with normal rights without relaunching (one prompt). If the first prompt has been left unanswered for more than 30 seconds, the second start asks too. Not fixed (by design).
- **Bringing an existing elevated window to the front is not confirmed**: whether a non-elevated start can bring an already elevated PC Mieru window forward has not been checked on a real machine (procedure B below).
- Files written while elevated may be owned by the Administrators group, so a later normal-rights start may not be able to replace them.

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

#### Per-process network traffic (2026-12-14, 0.7.5, "Measure traffic" in the GUI)

The comparison above could not measure per-process network traffic (ETW), so it was measured separately. On this PC (Windows 11, one PC), for one process that repeats the same requests (a copy of `powershell.exe` under another name), "Measure traffic" on the Processes page was pressed in a normal-rights window and in an administrator window, and watched for about 30 seconds each. One capture each.

- Measuring started in both windows and a value appeared on that process's row. In what was measured, no difference in the values was seen (around 25 kbps in both; one 46 kbps reading on the administrator side, treated as an outlier).
- In the normal-rights window, the measurement started an administrator NetMeter. This PC elevates without showing a prompt, so the UAC prompt itself was not seen. In the administrator window, measuring started without that step. This agrees with what the code says (as administrator, no UAC).
- Not measured: the traffic of other users' and system-side processes, other PCs, other kinds of traffic, the UAC prompt and answering "No". This is one PC and one kind of process, so it is not stated that administrator rights add no traffic.

**What the screen shows (only where there is evidence)**: when running with normal rights, a short note on starting as administrator is added in two places (worded differently in each: for network traffic, that the prompt goes away; for disks, that they "may be readable"), and never when elevated:

- The Processes page: the tooltip of the "-" in the network columns and the tooltip of the Measure network button, in the states that wait for the user's permission (off, declined). The words: "When started as administrator, Windows no longer asks (UAC) each time you measure". It says only that the prompt goes away, not that more becomes readable. A failed meter start (`Failed`) gets no hint, since its cause is not known to be rights.
- The Checks page, storage tab: the tooltip of the notice "Some disks could not be read with normal rights". The words: "May be readable when started as administrator" (not stated as a fact).

It is not added to other "not available" reasons (protected processes, location permission, a missing sensor, anything that needs a driver): there is no evidence that administrator rights would read them. The Settings page also lists what administrator rights add, in short; its "needs a driver" line means memory timings and CPU package/core temperatures (MSR). The CPU ACPI thermal zones (WMI) in the table above are read another way and may be readable as administrator (in the measurement, CPU temperature was "unsupported" even as administrator).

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
4. **Wait about a minute**: no second UAC prompt appears and no more windows open (one elevated window, no repeated prompt: the loop-guard check).
5. Try again answering No: one window with normal rights opens, with no message. Wait a minute here too: no prompt, no extra window.
6. Back to off: untick and restart. No prompt, not elevated.

**Procedure B: the task-manager route (IFEO)**

With IFEO set, press Ctrl+Shift+Esc. One window. If a PC Mieru window is already open, there is no prompt and no new window: the existing one comes to the front (or its taskbar button flashes).

**Procedure C: update from an administrator window, and the start-up apply (0.8.1, not run)**

Not run on a real machine yet. Use a spare PC (or one you can restore), with 0.8.1 installed and a newer release published. Before and after each step run the read-only `.\tools\update-elev-trial.ps1` (it does not elevate and writes nothing) in a normal PowerShell and keep the output.

1. **Update from an administrator window**: set the update check to Notify or Automatic, turn "Always start as administrator" on and start (answer Yes at UAC). Press Update on the update page. Expected: a small window (waiting, checking, downloading, verifying, switching), the administrator window closes, and the new version opens with **normal rights** (token normal in the script). No elevated process is the parent of `I\PCMieru.exe` (the helper's parent is explorer.exe).
2. **Explorer cannot be asked**: with explorer ended (keep a way to start it again from Task Manager's new task), press Update in the administrator window. Expected: nothing is closed, the `elevatednoshell` sentence appears, and no update or swap happens.
3. **Cancelling the helper**: press cancel in the small window during the download in step 1. Expected: a normal window opens and nothing is installed. Cancel does nothing once the hand-off has started.
4. **Start-up apply**: with the mode on Automatic and a newer version already staged, start with normal rights. Expected: "Switching to version X..." before any window, then the new version opens. With another PC Mieru open or a recording in progress it starts as usual and the update page says why.
5. **0.8.0 does not update itself**: a 0.8.0 with `admin.always=1` does not move to 0.8.1 by itself (see Traps). Only confirm it; install by hand.
6. At each step `LastUserUpdateRefusal` in `state.json` appears only when something was refused, and goes with the next press of Update or when that version is installed.

That the elevated process writes or runs nothing new for the update is checked only by reading the code and by the observation above (process parents and tokens); what an elevated window already does (saving `gui.ini`, writing `state.json` and `check.lock`) is outside that check.

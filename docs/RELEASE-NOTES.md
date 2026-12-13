# PCミエル の版ごとの変更

新しい版が上です。この表は 0.6.1 から書いています。それより前の版は GitHub の Releases ページを見てください。版の番号はタグ（`vX.Y.Z`）で決まります。このファイルは番号を決めません。

English: the changes per version, newest first. This file starts at 0.6.1; earlier versions are on the GitHub Releases page. The version number comes from the tag (`vX.Y.Z`), not from this file.

## 0.7.4

0.7.3 の変更を含みます。

**PCミエルを Windows のタスク マネージャーの代わりに開けるようになりました（任意）。**

- タスクバーの右クリックの「タスク マネージャー」や Ctrl+Shift+Esc で、PCミエルのプロセス画面が開きます。窓がすでにあれば、新しく作らずにその窓を前に出します。連打しても窓は増えません。
- 置き換えと元に戻す操作は、リポジトリの `assets` フォルダにある 2 つのバッチ（`PCMieru-Replace-TaskManager.cmd`・`PCMieru-Restore-TaskManager.cmd`）です。管理者権限が要ります（自動で昇格を求めます）。元に戻す側は、置き換えで書いた値だけを消します。
- プロセス画面の「Windows タスク マネージャーを開く」で、本物のタスク マネージャーを開けます。置き換えたままでも、本物が PCミエルに戻されることはありません。
- 2 つのバッチは、この版の zip には入れていません。0.7.3 以前の更新器は、zip に `.cmd` があると更新を受け付けないためです。この版が行き渡ってから、0.7.5 の zip に入れる予定です。それまでは、リポジトリから取って `PCMieru.exe` と同じフォルダに置いて使ってください。手順は `docs/TASKMGR.md` にあります。
- 窓が固まっているときは、その窓を前に出さず、新しく起動します。

**Windows の診断（MCP）に、読める項目が加わりました。**

- `get_windows_crash_timeline` に、WHEA-Logger（ハードウェアエラーの記録）の前後関係と、予期しない電源断（Kernel-Power 41）の詳細の有無が加わりました。文面は出さず、決まった語彙だけを返します。
- `get_display_protection` が、Miracast など間接出力につながった画面を `indirectOutput` として区別します。
- イベントログの照会が、項目が多いと Windows に拒否される問題を直しました。

**CI で時間に左右されて落ちることがあった試験を、さらに直しました。** 製品の動作は変わりません。

**確かめた範囲**

- タスク マネージャーの置き換えは、RTX 5070 を積んだ Windows 11 の 1 台で、置き換え・元に戻す・再度の置き換え、3 通りの起動、最小化からの前面化、本物の起動を試しました（2026-12-13）。ほかの Windows の版や、UAC の設定が違う PC では試していません。
- WHEA の記録と `indirectOutput` は、該当する記録や機器が無い PC で試したため、実データでの確認はまだです。

### English

Includes the changes of 0.7.3.

**PC Mieru can now open in place of Windows Task Manager (optional).**

- Taskbar right-click "Task Manager" and Ctrl+Shift+Esc open the Processes page of PC Mieru. If a window already exists it is brought to the front instead of a new one; pressing the keys repeatedly does not add windows.
- Replacing and restoring are two batches in the repository's `assets` folder (`PCMieru-Replace-TaskManager.cmd` and `PCMieru-Restore-TaskManager.cmd`). They need administrator rights (they ask for elevation themselves). Restore deletes only the value that Replace wrote.
- **Open Windows Task Manager** on the Processes page opens the real Task Manager, and it is not handed back to PC Mieru while the replacement is on.
- The two batches are not in this version's zip: updaters of 0.7.3 and older refuse a zip that contains a `.cmd`. They are planned for the 0.7.5 zip, after this version has spread. Until then, take them from the repository and put them in the same folder as `PCMieru.exe`; the steps are in `docs/TASKMGR.md`.
- If the existing window is not responding, it is not brought forward and a new one is started.

**The Windows diagnostics (MCP) can read more.**

- `get_windows_crash_timeline` adds the context of WHEA-Logger (hardware error records) and whether details of an unexpected power loss (Kernel-Power 41) exist. No message text is shown, only a fixed vocabulary.
- `get_display_protection` tells apart a display connected through an indirect output such as Miracast, as `indirectOutput`.
- Event-log queries no longer get rejected by Windows when they list many event IDs.

**More tests that sometimes failed on CI depending on timing were fixed.** The product's behaviour does not change.

**What was checked**

- The replacement was tried on one Windows 11 PC with an RTX 5070: replace, restore and replace again, three ways of starting, bringing a minimized window forward, and opening the real Task Manager (2026-12-13). Other Windows versions and PCs with other UAC settings have not been tried.
- WHEA records and `indirectOutput` were tried on a PC with no such records or devices, so they are not yet confirmed with real data.

## 0.7.3

0.7.2 の変更を含みます。

**Windows の診断（MCP）が、読み切れなかった所を正しく伝えるようになりました。**

- 失敗したサービス・ドライバの「今の状態」を、全部のサービス・ドライバまで探すようにしました。0.7.2 では、名前順で後ろの方（Windows Update、Defender、NVIDIA のカーネルドライバなど）に状態が付かないことがありました。
- 読む件数の上限に当たったとき、「この時刻以降は完全に読めた」という時刻（`completeFromUtc`）を返します。その時刻を `endUtc` に渡すと続きを読めます（境界の時刻の記録は重なることがあります）。順序を確かめられないときは、境界を返さず理由（`orderUnverified`）を返します。
- ツールの引数に説明を付けました。「見つからなかった」は「起きていない」とは限らないこと、管理者が要る読み取りは `get_windows_admin_guidance` を案内することを、サーバーの説明にも書きました。`energy report` の案内コマンドを、コマンド プロンプトで実行する形にそろえました。
- クラッシュのモジュール名などで、公開してよい既知の名前（`ucrtbase.dll`・`coreclr.dll`・`nvwgf2umx.dll`、信頼性モニターの `EventLog`・`UserPnp`）を、伏せ字にせず出します。

**報告に役立つ項目が加わりました。** 環境が違う PC で試した結果を、報告しやすくするためです。

- `get_hardware_details`（GPU）に、GPU の種別（`kind`・内蔵／単体）とその判定の根拠、取り外せる GPU か（`detachable`）が加わりました。読めないときは「取得できません」と理由を出します。
- `get_display_protection` の各行に、その画面をつないでいる GPU のメーカー（`adapterVendor`・`nvidia`／`amd`／`intel`／`other`／`unknown`）が加わりました。GPU の型番や識別子は出しません。

**確かめた範囲**

- 実機での試験は、RTX 5070 を 1 枚積んだ PC（NVIDIA）で行いました（2026-12-12〜13）。この PC では、GPU は単体・取り外せない、3 画面とも `nvidia` と出ます。外付け GPU（`detachable` が真になる場合）、AMD・Intel の GPU、複数メーカーの GPU を積んだ PC は、実機では確かめていません。報告をお待ちしています。
- CI で時間に左右されて落ちることがあった試験を、時計ではなく出来事の順で待つように直しました。製品の動作は変わりません。

### English

Includes the changes of 0.7.2.

**The Windows diagnostics (MCP) now say clearly what they could not read to the end.**

- The "current state" of a failed service or driver is now searched through all services and drivers. In 0.7.2 some names late in the list (Windows Update, Defender, the NVIDIA kernel driver and others) could be left without a state.
- When a read hits its count limit, the tools return the time from which everything was read in full (`completeFromUtc`). Pass it as `endUtc` to read on (records at the boundary time can repeat). When the order cannot be confirmed, no boundary is returned and the reason `orderUnverified` is given instead.
- Tool arguments now have descriptions. The server description says that "nothing found" does not always mean "did not happen", and that for reads that need administrator rights it points to `get_windows_admin_guidance`. The `energy report` guidance command is now written for Command Prompt.
- Known public names (`ucrtbase.dll`, `coreclr.dll`, `nvwgf2umx.dll`, and the Reliability Monitor sources `EventLog` and `UserPnp`) are shown instead of being redacted.

**Fields that help a compatibility report are added**, so that results from other kinds of PC are easy to report.

- `get_hardware_details` (GPU) adds the GPU kind (`kind`: integrated or discrete) with how it was decided, and whether the GPU is detachable (`detachable`). When it cannot be read, it says "not available" with the reason.
- Each row of `get_display_protection` adds the maker of the GPU the display is connected to (`adapterVendor`: `nvidia`, `amd`, `intel`, `other` or `unknown`). No GPU model or identifier is shown.

**What was checked**

- The real-machine trial ran on a PC with one RTX 5070 (NVIDIA) (2026-12-12 to 13). On this PC the GPU shows as discrete and not detachable, and all 3 displays show `nvidia`. External GPUs (where `detachable` would be true), AMD and Intel GPUs, and PCs with GPUs from several makers were not tried on real machines. Reports are welcome.
- Tests that could fail in CI depending on timing now wait for events instead of the clock. The product's behaviour does not change.

## 0.7.2

0.7.1 の変更を含みます。

**Windows の不調をたどる診断が MCP に加わりました。** 通常の権限で読むだけで、設定は変えません。呼ばれたときだけ読み、常に伏せ字です。

- `get_windows_crash_timeline`: アプリの異常終了・ハング、.NET の例外、WER、ブルースクリーン、表示ドライバーのタイムアウト、予期しない電源断を、前後 15 分の更新・ドライバー導入・サービス失敗と並べた時系列で返します。「近い」とは言いますが、原因とは断定しません。
- `get_windows_reliability`（信頼性モニターの記録と安定性指数）・`get_windows_failures`（失敗したサービス・ドライバー、Windows Update の失敗、ドライバーの日付）・`get_windows_boot_durations`（起動・終了の時間）・`get_windows_startup`（スタートアップ項目とタスク）・`get_windows_defender`（Defender の状態と検出）。
- `get_windows_admin_guidance`: 管理者でないと読めないもの（Security ログ、sfc、DISM、エネルギー レポートなど）は、管理者で実行するコマンドを文字で示すだけです。PCミエルが自分で昇格したり実行したりすることはありません。
- 読めなかったものは 0 で埋めず、理由を出します。この PC では起動・終了の時間のログが、通常の権限では読めませんでした。

**HDCP の診断がこの PC で答えを返すようになりました。**

- 出力ごとの HDCP の ON／OFF を読みます。診断するだけで、保護の設定は変えません。HDCP の版は、この方法では分かりません。
- ドライバーが返す証明書は、Windows に入っている Microsoft のファイルから確かめたルート鍵に固定して検証します。証明書の有効期間は、そのルートに連なるものに限って見ていません（OPM の証明書は期限でなく失効リストで管理される作りで、現行のドライバーは期限切れのものを返します）。失効の状況は確認していません。画面と MCP にもその旨が出ます。
- PlayReady のハードウェア DRM の照会も読めるようになりました。

**メモリのタイミングと XMP／EXPO** は、ドライバーなしでは読めません。部品ページと MCP に「この方法では取得できません」と、項目ごとに理由を出します。

**確かめた範囲**

- 実機での試験は、RTX 5070 を 1 枚積んだ PC（NVIDIA）で行いました（2026-12-11）。HDCP の ON を読めたのは、この PC の 3 画面（HDMI 1・DisplayPort 2）です。AMD・Intel の GPU、複数の GPU、外付け GPU、MST ハブ・ドックにつないだ表示は、実機では確かめていません。
- 診断の各ツールは、この PC 1 台の実ログと照らして確かめました。ログの保持期間やイベントの種類は PC によって違うため、「見つからなかった」は「起きていない」とは限りません。

### English

Includes the changes of 0.7.1.

**Diagnostics for tracing Windows problems are added to MCP.** They read with normal privileges only, change no setting, read only when called, and always redact.

- `get_windows_crash_timeline`: application crashes and hangs, .NET exceptions, WER, bug checks, display-driver timeouts and unexpected power loss, laid on one timeline with the updates, driver installs and service failures within 15 minutes before and after. It says "near", never "caused by".
- `get_windows_reliability` (Reliability Monitor records and stability index), `get_windows_failures` (failed services and drivers, failed Windows Update, driver dates), `get_windows_boot_durations` (boot and shutdown times), `get_windows_startup` (startup items and tasks) and `get_windows_defender` (Defender state and detections).
- `get_windows_admin_guidance`: for what needs administrator rights (Security log, sfc, DISM, energy report and so on) it only shows the command to run as administrator. PC Mieru never elevates or runs it itself.
- What cannot be read is shown with its reason, never filled with 0. On the trial PC the boot and shutdown time log could not be read with normal privileges.

**The HDCP diagnosis now answers on the trial PC.**

- It reads whether HDCP is ON or OFF per output. It only diagnoses and changes no protection setting. The HDCP version cannot be told by this method.
- The certificates the driver returns are verified against a Microsoft root key that was confirmed from files shipped in Windows and is pinned. Validity dates are ignored only for chains that lead to that root (OPM certificates are managed by a revocation list rather than by expiry, and current drivers return expired ones). Revocation status is not checked. The screen and MCP say so.
- The PlayReady hardware DRM query can now be read too.

**Memory timings and XMP/EXPO** cannot be read without a driver. The parts page and MCP show "not available by this method", with the reason for each item.

**What was checked**

- The real-machine trial ran on a PC with one RTX 5070 (NVIDIA) (2026-12-11). HDCP ON was read on this PC's 3 displays (1 HDMI, 2 DisplayPort). AMD and Intel GPUs, several GPUs, external GPUs, and displays behind MST hubs or docks were not tried on real machines.
- Each diagnostic tool was checked against the real logs of this one PC. Log retention and event types differ between PCs, so "nothing found" does not always mean "did not happen".

## 0.7.1

0.7.0 の変更を含みます。

**パーツの詳細が見られるようになりました。**

- CPU・メモリ・マザーボード・GPU の詳細を、PCミエルの画面と MCP で見られます。値を読めないときは、0 で埋めずに「取得できません」と理由を出します。CPU の動く値は、その画面を開いている間だけ読みます。
- GPU の詳細（ドライバー、PCIe の世代と幅、クロック、VRAM の使用量、ファン、電力、温度など）を読めます。NVIDIA は NVML、AMD は ADLX、Intel は IGCL の公式ライブラリを使い、PCミエルがカーネルドライバーを入れたり、MSR・SMBus・物理メモリを直接読んだりすることはありません。
- 表示の保護（HDCP・PlayReady）の診断が加わりました。診断するだけで、設定は変えません。環境によっては「判定できません」と出ます。
- MCP に `get_hardware_details`・`get_display_protection`・`get_hardware_history` が加わりました。どれも読むだけで、常に伏せ字です。シリアル番号・UUID・資産タグは出しません。

**確かめた範囲**

- 実機での試験は、RTX 5070 を 1 枚積んだ PC（NVIDIA）で行いました（2026-12-10）。AMD・Intel の GPU、同じ型番の GPU を複数積んだ PC、外付け GPU、MST ハブ・ドックにつないだ表示は、実機では確かめていません。
- 手元の PC では、CPU の実効クロックなど、取り方を確かめられない値は「取得できません」と表示されます。推測した値は出しません。

### English

Includes the changes of 0.7.0.

**Parts details are added.**

- PC Mieru and MCP show details of the CPU, memory, motherboard and GPU. A value that cannot be read is shown as unavailable with the reason, never filled with 0. The live CPU values are read only while their page is open.
- GPU details (driver, PCIe generation and width, clocks, VRAM use, fan, power, temperature and more) are read through the vendor's own libraries: NVML for NVIDIA, ADLX for AMD, IGCL for Intel. PC Mieru installs no kernel driver and reads no MSR, SMBus or physical memory.
- A diagnosis of display protection (HDCP and PlayReady) is added. It only diagnoses and changes no setting. On some setups it answers "cannot tell".
- MCP gains `get_hardware_details`, `get_display_protection` and `get_hardware_history`. All only read, and always redact. They never output serial numbers, UUIDs or asset tags.

**What was checked**

- The real-machine trial ran on a PC with one RTX 5070 (NVIDIA) (2026-12-10). AMD and Intel GPUs, PCs with several GPUs of the same model, external GPUs, and displays behind MST hubs or docks were not tried on real machines.
- On the trial PC, values whose reading method could not be confirmed, such as the CPU effective clock, are shown as unavailable. No guessed value is shown.

## 0.7.0

0.6.1 の変更を含みます。

**GPU の負荷点検が加わりました。**

- 「確認」の負荷タブで、CPU・メモリに加えて GPU を選べます。GPU に負荷をかけて、安定して動くかを調べます。動いている間、この PC は遅くなります。
- 対象は NVIDIA のグラフィックスカードで、温度を NVML で読めるものです。選べるのは PC に挿さっている実物のカードで、ドライバーが作る仮想の写しは出ません。AMD の GPU と CPU 内蔵の GPU には、負荷をかけません。
- 温度で守ります。開始時に 78 °C 以上なら始めません。実行中に 83 °C に達したら止めます。温度を読めないときも、負荷をかけません。
- 長さは 30 秒・2 分・5 分から選びます。いつでも止められます。
- 結果は履歴に保存され、あとから見られます。
- 負荷を始められるのは PCミエル の窓だけです。`pcmi.exe` のコマンドからも MCP からも始められません。MCP の `get_check_history` は、保存済みの GPU の結果を `{"kind":"gpu"}` で絞って読めるようになりました（読むだけで、確認は始めません）。
- 確かめた範囲: 実機での試験は、RTX 5070 を 1 枚積んだ PC で行いました（2026-11-29）。GPU を 2 つ持つノート PC や、同じ型番のカードを複数積んだ PC は、実機では試していません。そうした構成は、試験用のデータで確かめた範囲です。

### English

Includes the changes of 0.6.1.

**A GPU load check is added.**

- The load tab of Checks offers GPU next to CPU and memory. It puts a load on the GPU to see whether it runs steadily. The PC is slower while it runs.
- It works with NVIDIA graphics cards whose temperature can be read through NVML. The cards listed are the physical ones in the PC, not virtual copies made by a driver. It does not put a load on AMD GPUs or on the GPU inside a CPU.
- Temperature guards it. It does not start at 78 °C or above, and it stops if the GPU reaches 83 °C. It also puts no load on a GPU whose temperature it cannot read.
- The length is 30 seconds, 2 minutes or 5 minutes. It can be stopped at any time.
- The result is saved in the history and can be looked at later.
- A load can be started only from the PC Mieru window, not from `pcmi.exe` and not from MCP. The MCP tool `get_check_history` now takes `{"kind":"gpu"}` to list the saved GPU results (it only reads; it never starts a check).
- What was checked: the real-machine trial ran on a PC with one RTX 5070 (2026-11-29). Laptops with two GPUs and PCs with several cards of the same model were not tried on real machines; those layouts were checked with test data only.

## 0.6.1

**MCP に `get_parts_life` が加わりました。**

- パーツぐらしの今の様子を、AI が読めます。保存があるか、パーツごとのレベル、物語の進み、冒険の状態、最後に保存した時刻、旧アプリの保存が残っているか。保存ファイルを読むだけで、窓は開かず、保存も変えません。詳しくは [MCP.md](MCP.md)。
- `get_parts_life` が保存ファイルを読んでいる最中でも、パーツぐらしの窓が保存できるように変えました。

### English

**The MCP server gets `get_parts_life`.**

- An AI can read the current state of Parts Life: whether a save exists, the level of each part, the story progress, the adventure, when it was last saved, and whether an old app's save is still there. It only reads the save file: it does not open the window and does not change the save. See [MCP.md](MCP.md).
- The Parts Life window can now save while `get_parts_life` is reading the save file.

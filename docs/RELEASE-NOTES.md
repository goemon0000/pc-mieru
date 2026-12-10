# PCミエル の版ごとの変更

新しい版が上です。この表は 0.6.1 から書いています。それより前の版は GitHub の Releases ページを見てください。版の番号はタグ（`vX.Y.Z`）で決まります。このファイルは番号を決めません。

English: the changes per version, newest first. This file starts at 0.6.1; earlier versions are on the GitHub Releases page. The version number comes from the tag (`vX.Y.Z`), not from this file.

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

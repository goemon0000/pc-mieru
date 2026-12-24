# USB 版の画面・検査・道具・消去 仕様 v0.1（2026-12-24）

中古の PC を売る人が、OS の無い PC でも USB から起動して、検査・確認・データの消去までを 1 つの画面で行う。計測そのものと結果の形式は `SPEC-RESALE.md` §2・§6、この文書はその上に足した物だけを決める。

## 1. 守ること

1. **検査の起動では、内蔵ドライブへ書かない。** SPEC-RESALE §1-4 のまま。消去は起動メニューで別に選んだ時だけ動き、それ以外の起動では消去のプログラムが動くのを断る。
2. **測っていない事を良いと書かない。** 検査が通った時の言葉は「異常を検出せず」。「正常」「問題なし」「保証」「診断」は、プログラムの判定には使わない（人が目で見て答えた物は「問題なし（目視）」と書き分ける）。
3. **識別情報を出さない。** 画面・結果・シリアル端子のどれにも、シリアル番号・UUID・MAC アドレス・Windows のキー・持ち主の名前を出さない。機器のエラー文もそのまま出さない。例外は §5 の消去の対象を人が確かめる画面だけで、その画面は `Page.private = True` にして画像に残せなくする。
4. ネットワークは既定で使わない。自動で外へ送らない。LAN の中の母艦とつなぐ機能は §6。
5. 遅い CPU・少ないメモリで動く。X もウィンドウの部品も使わず、画面（`/dev/fb0`）へ直接描く。目安: メモリ 512 MB で起動して検査できる。
6. すべてキーボードだけで操作できる。マウス・タッチパッド・タッチ画面は、あれば使える。

## 2. 起動メニューと落ち方

| 項目 | カーネル引数 | 動き |
|---|---|---|
| PCMieru USB（既定・5 秒） | なし | 画面で検査と確認 |
| Memory test before start | `memtest=4` | カーネルが起動前にメモリを調べ、その後は既定と同じ |
| Basic display | `nomodeset` | 画面が乱れる PC 用。ファームウェアの画面のまま動く |
| Text screen | `pcmieru.mode=text` | 文字だけの画面で計測して保存（今までの動き） |
| Erase a drive（第 2 段） | `pcmieru.mode=erase` | §5 |

- 画面が開けない時（`/dev/fb0` が無い、色の並びを知らない、など）は、文字だけの画面で計測して保存する。
- 消去の起動で画面が開けない時は、文字の画面へは落とさず止まる。

## 3. 部品の決まり（`usb/app/modules/`）

検査・道具・出力は 1 つ 1 ファイル。他の部品・`ui.py`・`session.py` を変えずに載る。

| 名前 | 中身 |
|---|---|
| `KEY` | 部品の名前（ファイル名と同じ英小文字） |
| `KIND` | `pcm-condition/1` の `checks[].kind`（`cpu`・`memory`・`storage`・`system`・`gpu`）。無い物・目視の物・機械の異常ではない物（Windows 11 の要件）は `None` |
| `AUTO` | True なら「まとめて検査する」に入る。人の手が要らず、数分までの物だけ |
| `TEXT` | `{"<KEY>.<語>": ("日本語", "English")}`。`<KEY>.title` と `<KEY>.about` は必ず要る |
| `run(session, t, progress, cancelled)` | 検査をして record を返す。`t("cpu.warmUp")` で語を引き、`progress(文, 0〜1 か None)` で進み具合を出す。`cancelled()` を 1 秒に 1 回は見て、True ならすぐ片付けて `cancelled` の record を返す |
| `GROUP` | 任意。最初の画面での置き場所。`check`（既定・検査）・`hand`（手と目で確かめる）・`output`（出品と相談に使う）・`more` |
| `OUTPUTS` | 任意。`{名前: (拡張子, build(session) -> bytes)}`。保存のたびに `pcm-<名前>-*.<拡張子>` として書く。名前は英小文字、拡張子は `json`・`txt`・`png` |
| `lines(record, t)` | 結果の行 `[(名前, 値, 色)]`。色は `""`・`"dim"`・`"good"`・`"warning"`・`"danger"` |
| `page(app, session)` | 任意。人が操作する物が自分の `Page` を返す。結果は `session.record(module, record)` で渡す |

- record は JSON にできる dict。`status` は必須で `passed`・`attention`・`failed`・`unsupported`・`cancelled`・`error`、`seconds` は掛かった秒（整数）。人が答えた物は `"by": "person"`。値の名前は英語の camelCase で単位を付ける（`maxCelsius`）。**測れなかった値は `null`**。0 や既定値で埋めない。
- `failed` は、その検査が確かに見つけた誤り（計算の答え違い・メモリの不一致・読み取りエラー）だけ。温度が高い、速度が落ちた、は `attention`。調べる手段が無い時は `unsupported`、調べようとして失敗した時は `error`。
- `unsupported`・`error` には、分かる時だけ `"reason"` に決まった英語の語（例 `noSensor`・`commandFailed`）を入れる。機器やコマンドの文は入れない。
- 検査の条件（時間・スレッド数・調べた量・AC につながっていたか）と、時間で変わる値の記録（1 秒ごとまで）も record に入れてよい。画面に出さない値も、後で詳しく調べる人や AI のために残す。checkup の全体で 1 MiB まで。
- `/sys`・`/proc` は `session.path()`・`session.read()`、コマンドは `session.command()`、時間は `session.clock()`・`session.sleep()` を通す。試験が差し替えられるようにするため。長くかかるコマンドは `timeout=秒` と `cancelled=cancelled` を渡す（既定は 12 秒で切れる。中止は状態 `cancelled` の `Unavailable` になる）。
- `run` が例外で終わった時は、呼ぶ側が `{"status": "error"}` を記録し、`lines` は呼ばれない。
- `import` した時に機器を触らない。
- 試験は `usb/app/tests/test_<KEY>.py`。機器の無い CI の Linux で動き、壊した版（判定を逆にするなど）で赤くなることを確かめる。

### 今ある部品

| KEY | 中身 | まとめて検査 | 置き場所 |
|---|---|---|---|
| `cpu` | 全スレッドの計算を答え合わせしながら 3 分。温度・クロック・抑制を記録 | 入る | 検査 |
| `memory` | 空いているメモリへの書き込みと読み返し（stressapptest）。起動前の memtest の跡も読む | 入る | 検査 |
| `drives` | 内蔵ドライブの読み取り（1 台 1 分まで）と SMART・NVMe の自己申告。書き込まない | 入る | 検査 |
| `faults` | 起動してからの機器のエラー（ドライブ・PCIe・メモリ・温度など） | 入る | 検査 |
| `windows` | Windows 11 の要件に合うか | 入る | 検査 |
| `keyboard`・`screen`・`pointer` | キー・画面の色とムラ・マウスとタッチを人が確かめる | 入らない | 手と目 |
| `listing` | 出品用の文と画像（`pcm-listing-*.txt`・`pcm-card-*.png`） | 入らない | 出力 |
| `qr` | 出品用の短い文を QR で画面に出す | 入らない | 出力 |
| `analysis` | 分析用の 1 ファイル（`pcm-analysis/1`） | 入らない | 出力 |
| `boot` | 起動しない時の手がかり（区画・起動の登録・ファイルの状態）。読み取りだけ | 入らない | もっと |

保存のたびにすべての出力を作り直す。応答しないドライブを読むのは 1 台につき 1 回だけ。

## 4. 結果

- `pcm-condition-*.json`（`pcm-condition/1`）: 今までの計測に、`KIND` のある検査の要約を `checks[]` として足す。形は変えないので、今の Windows 版がそのまま読める。
  - `passed`→completed/ok、`attention`→completed/caution、`failed`→completed/check、`unsupported`→completed/unavailable、`cancelled`→stopped/unavailable、`error`→failed/unavailable。
- `pcm-checkup-*.json`（`pcm-checkup/1`）: 各検査の細かい値。`{ format, producer, measuredAtUtc, clockTrusted: false, checks: { "<KEY>": record } }`。
- 同じ起動の中で保存し直すと、その起動が書いたファイルだけを置き換える。前からあったファイルは上書きしない。
- `pcm-screen-*.png`: 画面の画像。どの画面でも F12 か PrintScreen、または右上の文字を押すと保存する。
- `pcm-listing-*.txt`・`pcm-card-*.png`: 出品用。貼り付けられる短い文と画像。測れなかった物・調べていない物も書く。
- `pcm-analysis-*.txt`: 分析用。人が読まない細かい値まで 1 つの文字ファイルにまとめ、先頭に AI への頼み方を書く。識別情報は常に伏せる（入れる選択肢は作らない）。
- 保存は condition → checkup → 出力の順。1 つ作れなくても残りは書き、全体は「保存できませんでした」とする。書く前に USB の空きを確かめる。
- USB メモリへ書くのは `usb/collector/main.py` の `save_payload` だけ。

## 5. データの消去（第 2 段）

中古の PC を手放す人が、その PC の内蔵ドライブを消す。最悪の失敗は、違うドライブを消すことと、消えていないのに消えたと言うこと。分からない事は分からないままにし、低い方の扱いにする。コードは `usb/app/erase/`（`plan.py` は判断だけで機器に触らない。`run.py` が実行する）。消去の起動（`pcmieru.mode=erase`）以外では、命令の実行部を作れない。

### 手法の順

前の手法が失敗した時だけ次へ進む。ドライブがまだ動いているかもしれない時（時間切れ・状態が読めない）は進まない。

| ドライブ | 順（NIST SP 800-88 Rev.2 の区分） |
|---|---|
| NVMe | Sanitize Block Erase（Purge）→ Sanitize Crypto Erase（Purge）→ Format NVM `--ses=1`（Clear）→ 全面上書き（Clear） |
| SATA SSD | SANITIZE BLOCK ERASE（Purge）→ CRYPTO SCRAMBLE（Purge）→ 拡張 SECURITY ERASE（Clear）→ 全面上書き（Clear） |
| HDD | SANITIZE OVERWRITE 1 回（Purge）→ 全面上書き 1 回（Clear） |
| 種類の分からない SATA | SANITIZE の対応している物 → 全面上書き |
| eMMC | Secure Erase と Sanitize の両方に対応と読めれば、その手法（区分は書かない）→ 全面上書き（Clear） |

- ドライブが対応を申告した手法だけを使う。NVMe と SATA の Sanitize が前回失敗したままなら、Sanitize だけを使う。
- HPA・DCO・AMA がある（`hiddenAreas`）、または読めない（`hiddenUnknown`）時は、上書きを Clear と呼ばず、「完了」にしない。DCO の復元（DCO restore）はしない。
- eMMC の boot0・boot1・汎用区画は対象外（`emmcBoot` の注記を出す）。
- NVMe の消去は、同じ SSD のすべての区画分け（namespace）に及ぶ。
- 上書きは、代替処理済みの不良セクタや予備領域など、OS から見えない所に届かない。記録にそう書く。

### 消せないドライブ（理由を画面に出す）

起動に使った USB、USB 接続（この段では対象外）、抜き差しできるドライブ、使用中（マウント・swap・holders・排他で開けない）、RAID・Intel RST などの配下で直接届かない物、TCG Locking が有効または確かめられない物、SATA のパスワードでロックされた物、消去の命令の途中の物、情報が読めない物。要る道具（`sg_raw`・`mmc` など）が無い時は `noTool`。

NVMe は、ディスクの前のコントローラーが 1 つに決まる時だけ扱う（multipath でディスクが `/sys/devices/virtual` の下にあっても、接続はコントローラーで判定する）。決まらない物と、namespace が 1 つも無いコントローラーは、「届かないドライブ」として一覧に出す。

電源: AC につながっていると確かめられるか、据え置き型で電池が無い PC だけで消す。ノートで AC が分からない時は消さない。筐体の種類が分からず（chassis_type が 1・2・読めない）、電池も無く AC も分からない時は、`plan["confirm"] = ["mainsPower"]` を返す。画面は `erase.confirm.mainsPower` のチェックを出し、入れられた鍵を `erase_drive` の `agreed` に渡す。

調べる命令は、機器を書き込み用に開かない（`sg_raw -R`）。命令の直前は `udevadm settle` を待ってから、使用中かをもう一度見る。書き込み可にするのはディスク全体のノードだけで、区画は読み取り専用のままにする。

NVMe の Security Send/Receive に対応する SSD は、先にプロトコルの一覧（00h）を読み、01h（TCG）が無ければ TCG ではないと扱う。namespace の数は、Namespace Management に対応しない SSD では有効な一覧（`list-ns`）と比べる。

TCG の確認に、SATA では消去の起動に `libata.allow_tpm=1` と `sg3-utils` が要る。無ければ、TCG に対応する SATA ドライブは「確かめられない」になる。

### 画面が使うもの（`import erase`）

| 名前 | 内容 |
|---|---|
| `erase.real_io(session)` | 本物の実行部。消去の起動でなければ例外。試験は偽の物を渡す |
| `erase.scan(session, io)` | ドライブの一覧 `[{"facts": …, "plan": …}]`。`io` は省けない |
| `erase.erase_drive(session, drive, io, progress, cancelled, agreed=())` | 選んだ 1 台を消し、`pcm-erase/1` の記録を返す。`progress(語の鍵, 0〜1 または None)` |
| `erase.lines(record, t)` | 記録を画面の行 `(項目, 値, 色)` にする |
| `erase.TEXT` | 日本語と英語の語。鍵は `erase.` で始まる |

- `plan["refusals"]` が空でないドライブは選ばせない（`t("erase.refuse." + 鍵)`）。`plan["methods"]` の先頭が最初の手法。`plan["notes"]` は確認の画面に出す（`erase.note.`）。`plan["confirm"]` はいつもあり、`agreed` に無い鍵が残れば `refused` / `power` で始めない。
- 確認の画面（`Page.private`）には、型番・容量・シリアル（`facts`）と手法を出し、容量の数字などを打ち込んでもらってから `erase_drive` を呼ぶ。
- ファームウェアの手法は途中で止められない。`progress` に `erase.stage.cannotStop` が来る。「中止」は終わりを待ってから全面の確認を省く。
- 凍結（frozen）の SATA では拡張 SECURITY ERASE を使わない。サスペンドでの解除は作らない。
- 消した後の区画表は作らない（「Windows のインストールの時に作られます」と書く）。

### 実行と確認

1. 命令の直前に、シリアル・WWN・容量・型番・デバイス番号を読み直す。1 つでも違えば止める。拒否の条件も読み直す。
2. 選んだドライブ（ディスク全体）だけ読み取り専用を解き、終わり方に関係なく区画もすべて読み取り専用にする。
3. 消す前に、中身のある（00 だけ・FF だけでない）標本を 32 個集める。等間隔の 32 か所で足りなければ、先頭 64 MiB の中、次にもっと細かい等間隔の点を読む（追加の探索は 120 秒まで、読み取りエラー 64 回まで）。持つのは位置とハッシュだけで、メモリの中だけ。
4. 完了はドライブの返事で決める。NVMe は Sanitize Status Log の SSTAT&7 が 1 か 4、SATA の SANITIZE は SD0 かつ「エラー無しで完了」。SATA の失敗（SD3）は hdparm が標準エラーにだけ書くので、この命令はそれも読む。命令が 0 を返しただけでは成功にしない。
5. 全面を読む（中止できる）。上書きはすべて 0 であること。ほかの手法は値が決まらないので、全面が同じ値（00 か FF）か、32 個以上の標本がすべて変わっていること。標本が 1 つでも変わっていなければ失敗、足りなければ「分からない」（`undetermined`）。
   上書きで書けない所は、4 KiB に割って飛ばし、最後まで書く。書けなかったバイト数を記録し（`attempts` の `writeErrorBytes`）、判定は `failed`（`writeError`）。1 MiB 続けて書けない時と、ノードが消えた時は止める。
6. SECURITY ERASE は既知のパスワード `pcmieru` を使う。失敗したら解除（security-disable）を試み、解除できなければ、パスワードと手順を画面と記録に出す。待つ上限は、容量を 30 MiB/s で割った見積もりより 1 時間以上長くする。eMMC の `mmc sanitize` には待つ時間（4 時間）を渡す。

### 記録 `pcm-erase/1`

言葉は「消去記録」。項目は、日時（PC の時計）・型番・容量・シリアルの末尾 4 桁・手法・命令・ドライブの返事・確認の範囲と結果・注意・道具の版・判定。判定は `completed`・`incomplete`・`failed`・`refused`・`cancelled`。ドライブの返事の成功と全面の確認がそろわない物は `completed` にしない。

「NIST 準拠・認定」「復元不可能」「100%」「DoD」「証明書」は書かない。言うのは「IEEE 2883-2022 が Purge に挙げる手法を実行し、ドライブが成功を返しました」まで。第三者の認証を受けていないことも書く。

## 6. LAN の中の母艦とつなぐ（第 3 段・遠隔の消去は第 4 段）

実装の前に、組み合わせ方と許可の形をこの節に書く。先に決めておく事:

- 画面と通信は同じ処理（`Session.run_all`・`Session.record`・`OUTPUTS` の `build`）を呼び、同じ結果を返す。部品の `run` は画面の部品を触らない。
- 既定は切。本人が検品する PC の画面で入れた時だけ待ち受け、LAN の外からは受けない。全部の USB に共通の鍵やパスワードを入れない。
- 受け付けるのは決まった操作だけ。任意のコマンドは受けない。
- 消去は、機体とドライブを指定した 1 回限りの許可を、検品する PC の画面で出した時だけ。通信が切れても、消去と記録は検品する PC の側で最後まで進む。

# 中古販売用のまとめと USB ブート版 仕様 v0.1（2026-12-22）

PC を中古で売る人が、計測した値からそのまま使える販売用の説明文を出す。OS の無い PC でも、USB から起動して同じ計測ができる。
本体の決まり（`SPEC.md`・`ARCHITECTURE.md`・`REDACTION.md`）はそのまま効く。ここに書くのは足す分だけ。

## 1. 守ること

1. **測っていない事を良い状態と書かない。** 読めなかった値は「測れず」と出し、行を黙って消さない。0・「正常」・「問題なし」に置き換えない。
2. **健康の保証・寿命の予測・故障の診断をしない。** 書くのは機器が報告した値と、機器自身が出した警告の有無まで。
3. **識別情報は形式に入れる場所が無い。** §2 の欄だけを書く（許可した欄だけを写す方式。後から伏せるのではない）。シリアル番号・UUID・PC 名・ユーザー名・MAC・IP・SSID・ボリューム名・ファイル名・資産タグは欄を作らない。
4. **対象の PC のディスクへ書かない。** USB 版は対象の区画をマウントもしない。
5. **送信しない。** 文はファイルかクリップボードへ、利用者が中身を見てから出す。
6. 計測値と手入力を混ぜない。文の中でも「計測」と「出品者の記入」を分けて見せる。

## 2. 計測結果の形式 `pcm-condition/1`

Windows 版と USB 版が同じ物を書く。③受け取り検品・④PC カルテもこの形式を使う。

- UTF-8（BOM なし）の JSON、1 ファイル 1 回の計測、256 KiB まで。
- ファイル名は `pcm-condition-<yyyyMMdd-HHmmss>.json`（UTC）。USB では `\PCMieru\results\`。
- 値の包みは本体と同じ語を使う。`{ "status": "ok|unsupported|denied|timeout|error|gone|notCollected", "value": …, "source": "nvme|ata|smbios|sysfs|…" }`。`value` は `ok` の時だけ。**`detail` は書かない**（パスや名前が入り得るため）。`source` は英小文字・数字・`.`・`-` の 32 文字まで。
- 2^53 を超え得る数は 10 進の文字列（下表の「大数」）。

```
{
  "format": "pcm-condition/1",
  "producer": { "app": "PCMieru" | "PCMieruUsb", "version": "0.10.0", "environment": "windows" | "usbLive" },
  "measuredAtUtc": "2026-12-22T06:00:00Z",
  "clockTrusted": true,
  "system":  { "manufacturer", "product", "chassis", "boardManufacturer", "boardProduct", "biosVersion", "biosDate", "secureBoot", "tpmVersion" },
  "cpu":     { "name", "cores", "threads", "maxClockMhz" },
  "memory":  { "totalBytes", "slotsTotal", "modules": Value<[ { "slot", "capacityBytes", "type", "speedMtPerSec", "manufacturer", "partNumber" } ]> },
  "gpus":    Value<[ { "name", "vendor", "pciId", "dedicatedBytes" } ]>,
  "storage": Value<[ { "index", "model", "firmware", "bus", "mediaType", "capacityBytes", "health" } ]>,
  "battery": Value<{ "present", "designMwh", "fullMwh", "cycleCount", "chemistry" }>,
  "displays":Value<[ { "widthPx", "heightPx", "diagonalInches", "internal" } ]>,
  "network": Value<[ { "kind": "ethernet|wifi|bluetooth", "linkSpeedBitsPerSec", "wifiStandard" } ]>,
  "thermal": Value<[ { "part": "cpu|gpu|storage|board", "index", "celsius" } ]>,
  "os":      { "name", "edition", "displayVersion" },
  "checks":  [ { "kind", "outcome", "verdict", "finishedAtUtc", "durationSec", "appVersion" } ]
}
```

- 引用符だけの葉はすべて `Value<T>`。一覧も `Value<[…]>` で、空の一覧は `ok` の時だけ「無い」と読む。
- `clockTrusted`: Windows 版は true。**USB 版は常に false**（PC の時計が現地時刻か UTC かを知る手段が無い。Windows を使っていた PC は現地時刻のことが多い）。false の時、文の計測日は書かれた日付を時差の変換なしで出し、「測った PC の時計による」と添える。true の時は表示する PC の現地の日付に直す。
- `capacityBytes`・`dedicatedBytes`・`totalBytes` は number（2^53 未満）。
- `checks[]` は素の値（`Value` で包まない）。`kind`=system/cpu/memory/storage/gpu、`outcome`=completed/stopped/failed、`verdict`=ok/caution/check/unavailable（`pcm-check/1` の語のまま）。
- 列挙の語（これ以外は `other`。読み取りでは未知の語を拒否する）: `chassis`=notebook/desktop/allInOne/tablet/mini/server/other、`bus`=nvme/sata/usb/emmc/raid/other、`mediaType`=ssd/hdd/emmc/other、`memory type`=ddr3/ddr4/ddr5/lpddr4/lpddr5/other。
- **空の一覧は「無い」と読まれる。読めない内蔵ディスクを黙って落とさない。** USB 版は、起動の直後に遅れて現れるディスクを落とさないよう、一覧が変わらなくなるまで見直してから読む。種類が分からない物は `bus`=other、ファームウェアの RAID で隠れた NVMe は `bus`=raid とし、中の値は「測れず」で 1 台として載せる。
- `storage` に載せるのは PC に内蔵の物だけ。USB 接続・仮想・ネットワークのディスク、SD カード、USB 版が起動した媒体は載せない。SD カードと決めるのは、種類が SD と読めた時だけ。
- Windows 版: 記憶域スペースに入れたドライブは、ふつう個別には見えず、台数も分からない。仮想ディスクの名前や容量は部品の値ではないので載せず、`bus`=other・中の値は「測れず」の行を、仮想ディスクの数によらず 1 つ載せる。
- 日付（`biosDate`）は `yyyy-MM-dd`。直せない書き方なら `error`。

`health`（`Value<…>`。ドライブごとに読めない事がある）:

| 欄 | 型 | 意味 |
|---|---|---|
| `kind` | `nvme`/`ata` | 素の列挙値 |
| `temperatureC` | number | 計測した時の温度 |
| `powerOnHours`・`powerCycles` | 大数 | ATA は属性 9・12。属性 9 の数え方は機種によるので、文では「ドライブの報告値」と添える |
| `unsafeShutdowns` | 大数 | NVMe だけ。ATA は `unsupported`（属性 192 はヘッドの退避の回数で、正常な終了でも増える機種がある） |
| `dataWrittenBytes`・`dataReadBytes` | 大数 | ATA は単位が分かる機種だけ。分からなければ `unsupported` |
| `percentageUsed` | number | NVMe の値。100 を超え得る。切り詰めない |
| `availableSparePercent`・`availableSpareThresholdPercent` | number | |
| `criticalWarning` | int | NVMe の旗（ビットの値のまま。0〜255。外れた値は拒否し、Windows 側の組み立てでは `error`） |
| `mediaErrors` | 大数 | NVMe |
| `smartPassed` | bool | ATA の SMART RETURN STATUS。NVMe は `unsupported` |
| `reallocatedSectors`・`pendingSectors`・`offlineUncorrectable`・`crcErrors` | 大数 | ATA 属性 5・197・198・199 の raw |

### 読み取り（取り込み）の規則

USB のファイルは信用しない入力として扱う。

- 256 KiB 超・UTF-8 でない・キーの重複・深さ 16 超・`format` 違いは拒否し、理由を 1 文で出す。`pcm-condition/` の後ろの版が大きい物は「新しい版で作られた」と言う。
- 知らないキーは無視する。必須の節が無い、型が違う、`status` と `value` の有無が食い違う物は拒否する（部分的に読まない）。
- 文字列は 128 文字まで（UTF-16 の数）。制御文字・双方向制御文字・U+2028/2029・U+FFFD を含む物は拒否する。一覧は 64 件まで。
- 自由な文字列に、メールアドレス・パス・MAC アドレスなど人や PC を見分ける物があれば、その欄を丸ごと `error`（測れず）にする。一部だけ伏せた型番は見せない。版の欄（BIOS・TPM・ファームウェア・OS）では `1.2.3.4` の形を住所と見なさない。Windows 側の組み立ても同じ規則を通し、加えてこの PC のユーザー名・PC 名・シリアルの写しを除く（`ConditionPrivacy`）。`producer.version` に同じ物があるファイルは拒否する。
- 数の範囲を見る（負の数・容量 2^53 以上・温度 -60〜200 の外は拒否）。
- 時刻が未来（+1 日超）でも拒否せず、`clockTrusted=false` と同じ扱いにする。

## 3. 出品者の記入 `pcm-listing/1`

計測とは別のファイル。この PC の中にだけ置き、USB の結果には混ぜない。すべて任意。

| 欄 | 内容 |
|---|---|
| `purchasedAt` | `yyyy-MM` か `yyyy`。未来は不可 |
| `purchasedAs` | `new`/`used`/`built`/`unknown` |
| `warrantyUntil` | `yyyy-MM` |
| `usage` | 使い方（自由文 200 字） |
| `smoking`・`pets` | `yes`/`no`/未記入 |
| `cosmetic` | 傷・汚れ（400 字） |
| `defects` | 分かっている不具合（400 字） |
| `repairs` | 交換・修理した所（400 字） |
| `accessories` | 付属品（400 字） |
| `osIncluded` | OS と使用権の扱い（200 字） |
| `wiped` | データの消去: `done`/`willDo`/未記入。方法は自由文 100 字 |

- 未記入の欄は文に「（未記入）」と出さず、画面の「まだ書いていない欄」に並べる。ただし `defects` が空の時に「不具合なし」と書かない。
- 自由文に、メールアドレス・電話番号・シリアルらしい形があれば画面で知らせる（消さない）。

## 4. 販売用の文

書式なしの文字列。2 種類。

- **短い版**: 1,000 文字以内（UTF-16 の数）。入り切らない時は §4.1 の下から行を落とし、落とした事を画面で言う。**注意の行と「測れず」のまとめは落とさない。**
- **詳しい版**: 全部。

```
【PC の構成（計測）】
機種: LENOVO ThinkPad X1（ノート）
CPU: … 8コア16スレッド
メモリ: 16 GB（8 GB×2・DDR5-5600・空き 0）
…
【記憶媒体の状態（計測）】
1. Samsung … 1 TB（NVMe SSD）
   使用時間 4,321 時間／電源投入 1,234 回／書き込み 23.4 TB
   消耗の目安 3%（ドライブの報告）／予備領域 100%／ドライブの警告 なし
【電池（計測）】
設計 57.0 Wh → 満充電 49.2 Wh（86%）／充電回数 212
【動作の点検】
CPU の点検 10 分: 最後まで完了（2026-12-20）
【測れなかった物】
・2 台目の記憶媒体の状態
【出品者の記入】
購入時期: 2023 年 4 月（新品で購入）
…
計測: 2026-12-22／PCミエル 0.10.0（Windows 上で計測）
計測した時点の値で、今後の動作を保証する物ではありません。
```

### 4.1 並びと、注意の行

落とす順（下から先に落とす）: 注意・測れず → 構成の要（CPU・メモリ・GPU・記憶媒体）→ 記憶媒体の状態 → 電池 → 出品者の記入 → 点検 → 機種の細目 → 画面・ネットワーク。

注意の行は、機器の報告が次に当たる時だけ出す。言い切るのは「機器がそう報告した」まで。

- NVMe: `criticalWarning` ≠ 0、`availableSpare` < しきい値、`percentageUsed` ≥ 100、`mediaErrors` > 0
- ATA: `smartPassed` = false、再割り当て・保留・回復不能 > 0
- 点検: 最後まで行かなかった物、エラーを見つけた物

「ドライブの警告 なし」と書けるのは、NVMe は `criticalWarning` が `ok` で 0、ATA は `smartPassed` が `ok` で true の時だけ。それ以外は「測れず」。

点検の履歴に読めない記録がある時は「一部の点検履歴を読み取れませんでした。」と書き、「点検の記録なし」とは書かない。測れなかった物にも載せる。

見本のデータ（出どころが `fake`）から作った文は、先頭の行に「【サンプル】実際の計測ではありません」を付ける。短い版でも落とさない。

電池の割合は `fullMwh / designMwh`。どちらかが `ok` でない、または設計が 0 なら「測れず」。100% を超えたらそのまま出す。

## 5. Windows 版の置き場

- `PcMieru.Core/Resale/`: 形式（DTO と専用の JsonSerializerContext）・本体の `HardwareInfo`＋`DriveHealth` からの組み立て・取り込み・文の描画。**UI に依存しない。** 組み立ては欄ごとの写しで、`HardwareInfo` をそのまま直列化しない。
- 型番の欄は、同じ PC のシリアルの写しを含むことがある。`SerialMatcher` を通してから書く。
- 点検は Core から `PcMieru.Checks` を参照できない。Core は点検の要約の列を引数で受け、GUI/CLI が履歴から渡す。履歴は同じ PC の物とは限らないので、日付を必ず添える。
- CLI: `pcmi resale [--from <condition.json>] [--notes <listing.json>] [--short] [--json] [-o <file>] [--force]`。`--json` は `pcm-condition/1` を出す。
- GUI: ページ「中古販売」を `checks` の後に足す。左に「測る物を選ぶ（この PC／USB の結果を開く）」と記入欄、右に文の下書き（読み取り専用・短い/詳しいの切り替え・文字数）。「コピー」と「保存」は下書きが見えている時だけ押せる。USB を開いた時は「別の PC で測った結果」と見出しに出す。
- 記入は GUI の設定と同じフォルダに保存し、「記入を消す」を置く。開いた結果の記入は `resale-notes/<結果の SHA-256>.json` に分ける（ファイル名でなく中身で見分ける）。2 つの窓で同じ記入を開いた時は、それぞれが変えた欄だけを書く。読めない記入のファイルは上書きせず、名前を変えて残す。

## 6. USB ブート版

### 6.1 土台

Debian 13（trixie）を元にした専用の起動イメージ。

- **Windows PE は使わない。** 公式の用途は展開と復旧で、ハードの検査には別の製品が案内されている。第三者の製品に付けての再配布も認められていない（Microsoft Q&A の回答。約款の本文は未確認だが、用途だけで外れる）。
- 起動の鎖は Debian が署名済みで配る shim → GRUB → kernel をそのまま使い、自分で署名しない。自作の kernel モジュールを入れない。
- 13.6 以降の shim は Microsoft の 2011 と 2023 の両方の CA で署名されている（Debian の公表）。**作ったイメージの shim に両方の署名があることをビルドで検査する。** 第三者 CA を既定で切っている機種（一部のノート）では、設定を変えないと起動しない。案内に書く。
- UEFI x64 だけ。レガシー BIOS・Arm・T2 以降の Mac は対象外。

### 6.2 配布と作り方

- ZIP を 1 本。中身を **FAT32 の USB メモリの直下に展開する**だけで起動できる（`\EFI\BOOT\BOOTX64.EFI`）。書き込みの道具は要らない。exFAT・NTFS の USB では起動しない機種が多い。Windows の標準の画面は 32 GB を超える USB を FAT32 にできないことがあるので、案内は 32 GB 以下を勧める。
- `\live\filesystem.squashfs` は 4 GiB 未満（FAT32 の上限）。目標は ZIP で 600 MB 以下。
- ビルドは `usb/build/` の台本 1 本。版は Debian の snapshot の日時で固定し、使った全パッケージの名前・版・ライセンスを一覧にして同梱する。
- GPL 等のソース: Release に、同梱したパッケージのソース一式を同じ場所で置く。量が大きすぎる時は公開の前に別の方法を決める（未決定のまま公開しない）。
- ZIP の中の `\PCMieru\README.txt` に、使い方・保存される物・ライセンスの置き場を日本語と英語で書く。

### 6.3 起動してから

1. GRUB の待ち 3 秒 → 自動で起動。kernel の引数に `toram` は付けない。
2. **対象のディスクに触れない**: 自動マウント・swap・LVM/RAID の組み立てを切る。内蔵の区画をマウントしない。ネットワークの設定をしない（NIC の接続もしない）。
3. 収集プログラム（Python 標準ライブラリだけ・root）が tty1 に進み具合を出す。使う道具は `nvme-cli`・`smartmontools`・`dmidecode`・sysfs。SMART の自己診断は始めない（読み取りだけ）。
4. 起動した USB の区画だけを書き込み可にし、`\PCMieru\results\` へ一時ファイル → fsync → 改名で書く。書いた後に読み直して一致を確かめ、読み取り専用へ戻す。USB の見分けは live-boot が使った媒体で行い、名前や容量で推測しない。
5. 画面に要約と「保存しました／保存できませんでした」、「Enter で電源を切る」を出す。画面の文は日本語と英語。日本語が出せない端末では英語だけにする。
6. 計測の失敗は、その欄だけを `error` 等にして続ける。全体が失敗しても電源を切れる。

### 6.4 確かめ方

- 仮想（QEMU/KVM・OVMF のセキュアブート有効）: 起動、NVMe と SATA の模擬、警告の旗を立てた NVMe、保存、**内蔵ディスクのイメージのハッシュが起動の前後で同じ**、Windows 側の取り込みで同じ文が出る。
- 仮想では確かめられない物（電池・温度・本物の SMART・実機の USB 起動とセキュアブート・時計）は、確かめるまで「実機では未確認」と書く。

## 7. 受け取り検品（③）

買った人が、出品者から受け取った `pcm-condition/1`（出品時）と、届いた PC の計測（受け取り後）を並べる。初期不良を申し出られる期間のうちに、説明と違う所を見つけるための物。

- 入力はどちらも `pcm-condition/1`。受け取り後は「この PC」か USB の結果。どちらも信用しない入力として §2 の規則で読む。
- **形式にシリアル番号は無い。だから「同じ個体」とは言えない。** 全部一致しても「見比べた値に違いはありません」までにし、「同じ PC です」「本物です」と書かない。
- 行は 5 種類: `same` 一致／`changed` 違う／`decreased` 減るはずのない値が減っている／`notCompared` どちらかが測れず／`onlyOne` 片方にだけある。`notCompared` を一致に数えない。まとめの行には、見比べた数と見比べられなかった数の両方を出す。
- 見比べる欄:
  - 構成（同じはずの物）: 機種・CPU 名・コア数・メモリの合計と各モジュールの容量/型番・GPU 名・記憶媒体の型番/容量・電池の設計容量・画面の大きさ。
  - 増えるだけの値: `powerOnHours`・`powerCycles`・`unsafeShutdowns`・`dataWrittenBytes`・`dataReadBytes`・`mediaErrors`・電池の `cycleCount`。受け取り後が少なければ `decreased`。増えた分は差を出す（出品の後にどれだけ使われたか）。`reallocatedSectors` は増えた時に `changed`、減った時に `decreased`。
  - 動く値（差だけ見せ、違いに数えない）: 温度・電池の満充電量・`percentageUsed`・予備領域・BIOS の版・OS。
- 一覧の組み合わせ: 並び順に頼らない。型番と容量が同じ物どうしを組にし、同じ型番が 2 つ以上ある時は使用時間の順に当て、「同じ型番が複数あるため、組み合わせは推定」と添える。相手のいない物は `onlyOne`。
- `decreased` の文は値と事実だけ:「使用時間が出品時より少なくなっています（出品時 4,321 時間 → 受け取り後 120 時間）。別の部品に替わったか、値が初期化された時に起こります。」出品者を責める語・詐欺の判定は書かない。
- 計測の環境（Windows／USB）が違う時は、読める欄が違うことを 1 行で添える。日付の前後は、両方の `clockTrusted` が true の時だけ見る。
- CLI: `pcmi resale --compare <出品時.json> [--from <受け取り後.json>] [-o <file>]`（`--json` とは併用不可）。`--from` が無ければこの PC を測る。終了コードは違いの有無で変えない（違い＝失敗ではない）。
- GUI: ページ「中古販売」の中に「届いた PC を見比べる」を置く。違い・減っている値を上、一致を下に畳む。

## 8. 進める順

- A1 Core（形式・組み立て・取り込み・文）＋CLI ／ B1 USB の収集プログラム＋イメージのビルド — 並列。形式の見本は `tests/Shared/condition/` の JSON で両方が読む。
- A2 GUI ／ B2 仮想での通し試験
- ③受け取り検品（§7）: A1・A2 の後。

## 9. PCカルテ（④ 自分の PC の月ごとの記録）
履歴タブに無い「ドライブの値・温度・GPU のファンが月ごとにどう変わったか」だけを扱う。検査の結果は履歴タブの担当で、ここには入れない。

- **記録するもの**: 1 記録 = その時の 1 回の測定。`pcm-condition/1`（§2）と、その形に無い GPU の温度・ファンを包む。`pcm-condition/1` は変えない（USB 版も書くため）。
- **読めるのは GPU のファンだけ**。CPU とケースのファンは読めないので、読んでいないと画面に書く。
- **置き場**: `%LOCALAPPDATA%\PCMieru\karte`。この PC の中だけ。送らない。常駐・タスク・サービス・裏での測り続けは無い。

### 形式 `pcm-karte/1`
| 項目 | 中身 |
|---|---|
| `format` | `pcm-karte/1` |
| `id` | 記録の番号（32 桁の 16 進小文字。乱数。PC を表さない） |
| `condition` | `pcm-condition/1` の全体。`checks` は空 |
| `gpuSensors` | `{status, source, value?}` で包んだ `[{index, name, celsius, fanPercent, fanRpm}]`。`index` 以外は 1 つずつ同じ形で包む |

- 記録の時刻は `condition.measuredAtUtc`。ほかに時刻を持たない。
- ファンの範囲: % は 0〜100、回転数は 0〜30000 の整数。温度は -60〜200。0 は「止まっていた」で、測れずではない。
- GPU の名前にも §2 の番号・住所・名前の検査をかける。当たったら値ごと「測れず（error）」。

### 保存
- ファイル名は `karte-<UTC>-<id>.json`。1 記録 1 ファイル。書いた後は書き換えない。
- 書き方・壊れた物の退避・フォルダの確かめ方は検査の履歴と同じ部品を使う（一時ファイルに書いて flush し、置き換えない改名で確定。壊れた物は `.bad-<UTC>` へ退避）。
- 1 ファイル 272 KiB（包む中身の上限 256 KiB ＋ 16 KiB）まで。
- **1,200 件まで**。超えたら古い月から、その月の最後ではない記録を消す。月の表は各月の最後の記録で作るので、消しても表の数字は変わらない。各月の最後の記録と、今書いた記録は自動では消さない。

### 読み込み（保存したファイルも信用しない）
- §2 と同じ検査（大きさ・BOM 無し UTF-8・重複キー・深さ 16・配列 64・文字列・範囲）を包みの全体にかけ、`condition` はさらに `pcm-condition/1` として読む。
- ファイル名の時刻・番号と中身が違う物は壊れた物として扱う。
- 版が新しい物・使用中の物・権限が無い物は、動かさず、消さず、件数を出す。
- 一度に読むのは新しい方から 2,000 件まで。残りがあれば件数を出す。

### 記録する時
- ボタン「今の状態を記録」、`pcmi karte --record`、設定「PCミエルを開いた日に 1 回記録する」（**初期値はオフ**）。
- 自動は 1 日（この PC の時刻）に 1 回まで。その日の記録が手動でもあれば足さない。消した後に開き直しても、その日は足さない。
- 自動は画面が出てから時間を置いて裏で 1 回だけ読む。**Windows が休ませているドライブは起こさず、その回は測れずとする**。管理者の確認は出さない。失敗してもその日はやり直さず、タブに出す。
- 見本のデータは記録しない。

### 月ごとの表
- 1 行 = 1 か月 × 1 ドライブ。月はこの PC の時刻で区切り、**その月の最後の記録**を使う。
- 出す値: 書き込んだ量（前の月との差と累計）・使用時間・使用率・予備領域・ドライブの警告・温度・GPU の温度とファン。温度とファンは「記録した時の値」と書く。月の平均ではない。
- **記録の無い月は「記録なし」の行にする。間を埋めない。** 続く空きは 1 行にまとめる。空きをまたぐ差は、いつの記録からの差かを添える。
- 測れない値は「測れず」。差は両方が測れた時だけ出す。
- 記録が 0 件・1 件・1 か月分だけの時は、変化をまだ出せないと書く。
- **寿命の予測・故障の診断・「健康」などの評価はしない。**
- 時計が正しくなかった記録（`clockTrusted=false`、または今より 1 日を超えて先の日時）は表に入れず、件数を出す。

### 同じドライブと見る規則
- 形に製造番号は無い。**型番と容量が同じ物を同じ線とみなす。** 同じ型番・容量の別の品に替わっても、値が減らない限り分からない。
- 1 つの記録に同じ型番・容量が 2 台以上ある時は、使用時間が無理なく続く組み合わせにし、「同じ型番が複数あるため、組み合わせは推定」と書く。
- 増えるだけの値（使用時間・書き込んだ量・電源を入れた回数）が減ったら、**そこから新しい線にし、どの値がいくつからいくつに減ったかを書く**。理由は決めつけない（別のドライブに替わった・値が初期化された・PC の時計が変わった、のどれでも起こる）。

### 消す
- 1 件だけ、または全部。どちらも、消す記録の日時か件数を書いた確認の後だけ。
- 「全部」には、読めない記録と退避した物も入る。戻せない。

### CLI
- `pcmi karte`: 月ごとの表を出すだけ。何も書かない（壊れた物の退避もしない）。
- `pcmi karte --record`: 今の状態を 1 件記録する。

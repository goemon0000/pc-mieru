# 出力の伏せ字（Redactor）: 文字列フィールドの分類表

日本語が先、English follows below.

---

## 日本語

### 目的

`pcmi report`、GUI のレポート、MCP の出力は、貼り付けて人に見せることがある。
そのため Redactor が「人が名前を付けられる自由文」と「1 台を他の 1 台から見分けられる識別子」を残さないようにする。
Collector / Contract のモデルに出てくる文字列フィールドを全部数え、次の 3 つに分けた。

| 区分 | 意味 | 扱い |
|---|---|---|
| 隠す (Hidden) | 人が名付けられる、または 1 台に固有 | 常に `<redacted>` にする。空文字は空のまま |
| 既知なら残す (KeptWhenKnown) | 標準の値なら診断に要るが、人が付けた値もありうる | 既知の形のときだけ残す。それ以外は `<redacted>` |
| 残す (Kept) | ハードウェア・ファームウェア・OS が決める値 | そのまま。モデル名・ベンダー名・ドライバ版は診断の本体なので隠さない |

### 仕組み（既存のものを使う。新しいのは 1 つだけ）

1. `SimpleRedactor.BlankedPaths`: JSON の木のパス（末尾一致、`[]` は配列）で隠す。`Value<T>` の `value` はパスの一部に数えない。隠した `Value` は status を残し、値だけ `<redacted>` にする。
2. 内容による除去: すべての文字列に、ユーザー名・PC 名・ホームフォルダ・IP・MAC・LUID などの形の正規表現をかける。シリアル番号の形を探す規則は無い（シリアルは欄の名前で隠す）。
3. 新規: `KeptWhenKnown`（パス + 判定）。内容除去のあとの文字が既知の形に合うときだけ残す。`Value<T>` の `value` は包みと同じパスなので、1 か所の判定で素の文字列にも包みにも効く。

MCP の `get_report` は `ReportBuilder.Prepare` を通らず `RedactJson` だけを呼ぶ。
そのため live の NIC 名（`system.nics[].name`）も `BlankedPaths` に入れた。

0.7.8 で足したもの:

- `BlankedPaths` に `gpus[].luid`、`system.gpus[].id`、`system.nics[].id` を追加した（下の「機器固有の識別子」）。
- 内容除去に **LUID の形**（`luid_0x........_0x........`）を 1 つ足した。所見の id（`gpu.temperatureHigh:<GPU の id>`）と、ドライバが名前をくれない GPU の代わりの名前に LUID が入り込むので、パスだけでは塞げない。`luid_<id>` に置き換える。
- **GUID の形による内容除去は入れていない。** 理由は「機器固有の識別子」の節に書く。

### 分類表

#### 隠す

| パス | 根拠 |
|---|---|
| `hardware.network[].details.description` | 接続名（"○○のWi-Fi"）。Windows で所有者が付け替えられる。**0.7.7 で追加** |
| `hardware.network[].name` | setupapi の機器名（アダプターの型番）。0.7.6 の時点で既に隠しており、そのまま隠す（型番そのものなので、守りとしては控えめな扱い） |
| `summary.system.nics[].name` / `system.nics[].name` | live の NIC 名（InterfaceAlias）。所有者が付け替える。`details.description` も同じ InterfaceAlias。**0.7.7 で追加** |
| `hardware.network[].ssid` / `macAddress` / `ipAddresses[]` / `dnsServers[]` | 自分のネットワーク・機器を特定する |
| `hardware.storage[].volumes[].label` | ドライブのラベル（人が入力） |
| `hardware.audio[].name` / `details.adapter` | Bluetooth / USB の機器名から Windows が作る名前。付け替え可 |
| `hardware.displays[].details.monitorName` | EDID の名前記述子（0xFC）。残している `displays[].model` と同じ値なので、伏せても守りとしては意味がないが無害。0.7.6 の時点で隠していたので継続 |
| `hardware.usb[].name` | USB 製品文字列（iPhone は「○○のiPhone」） |
| `hardware.usb[].parentId` | 親デバイスの**名前**を書いた文。名前は FriendlyName、なければ DeviceDesc、なければ BusReportedName、なければ "USB device"。親が VID/PID を持てば ` (VID_xxxx&PID_xxxx)` を添え、持たなければ ` on <親のさらに親の名前>` を添える（root hub の子は `<hub 名> on <コントローラ名>`）。root hub 自身の `parentId` はホストコントローラの名前そのもの。デバイスインスタンス id ではない。親の `usb[].name` と同じ、付け替えられる名前が子に出るので同じく隠す。**0.7.7 で追加** |
| `serialNumber`（board / chassis / system / displays / memory modules / storage の 6 か所） | 1 台に固有 |
| `hardware.gpus[].luid` / `summary.system.gpus[].id` / `system.gpus[].id` | GPU の LUID（`luid_0x..._0x...`）。その起動中のアダプタの id で、live の GPU id は同じ文字列。名前ではないが 1 台の GPU を指す。診断はモデル・ベンダー・PCI id・ドライバで足りる。**0.7.8 で追加**（内容除去の LUID の形も同時に） |
| `summary.system.nics[].id` / `system.nics[].id` | NIC の NetCfgInstanceId（GUID）。その Windows のそのカードに 1 度だけ作られ、変わらない。名前ではないが 1 台を指す。**0.7.8 で追加**（0.7.7 までは残していた） |
| `details.commandLine`（プロセス） | パス・ユーザー名・秘密を含みうる |

#### 既知なら残す（0.7.7 で追加）

| パス | 残す条件 | 根拠 |
|---|---|---|
| `hardware.os.powerPlan` | Balanced / High performance / Power saver / Ultimate Performance（と日本語の 4 つ: バランス / 高パフォーマンス / 省電力 / 究極のパフォーマンス） | カスタム電源プランは所有者か OEM ツールが名付ける |
| `details.owner`（プロセス） | `NT AUTHORITY\SYSTEM` / `LOCAL SERVICE` / `NETWORK SERVICE`、`NT SERVICE\*`、`Window Manager\DWM-n`、`Font Driver Host\UMFD-n`、既に `<host>\<user>` / `<user>` に直したもの | 他人のアカウント名は隠す |
| `details.path`（プロセス） | `X:\Windows\`、`X:\Program Files\`、`X:\Program Files (x86)\`、`X:\ProgramData\Microsoft\`、`%USERPROFILE%\AppData\` の下。ただし `..` の区間を含むパスは標準とみなさず隠す | それ以外のフォルダは人が名付ける |

#### 残す（主なもの）

| パス | 根拠 |
|---|---|
| `hardware.board.*`（manufacturer / product / BIOS / chassis / system の各文字列。シリアルを除く） | SMBIOS / BIOS に製造元が書く。診断の本体 |
| `hardware.cpu.*` | CPUID / SMBIOS の型番・ベンダー・ソケット |
| `hardware.gpus[].*` | モデル・ベンダー・ドライバ版・PCI id |
| `hardware.displays[]` の manufacturer / model / pnpId / 解像度 | モニター製造元の EDID（名前記述子の `monitorName` は同じ値だが別に隠している） |
| `hardware.memory` のモジュール情報（シリアルを除く） | SMBIOS |
| `hardware.network[]` の driverVersion / wifiBand / wifiStandard | アダプタが決める |
| `hardware.os.*`（powerPlan を除く） | Windows の版・ビルド・ロケール・起動時刻 |
| `hardware.storage[]` の model / firmware / driver / パーティション / fileSystem / letter | ドライブの製造元と Windows が決める |
| `hardware.usb[]` の vendorId / productId / class / location / service | デバイスとドライバが決める |
| `hardware.audio[]` の formFactor / state、`hardware.battery` の chemistry / status | Windows の列挙値 / バッテリー |
| 各 `schemaVersion`、SMART 属性名、ドライブ model | 定数・製造元 |
| live の disk の id と name、gpu の name、engines[].type、batteryState | 計測値の名札。NIC の name と id、GPU の id は隠す（上の表）。disk の id は `PhysicalDriveN` 形（ディスク番号）の名札で、シリアルではない |
| 所見（observations）の id / messageKey / args / evidence | キー + 計測数値。args はドライブ名・プロセス名。id に GPU の LUID が入る所見は、内容除去の LUID の形で `luid_<id>` になる |
| プロセスのイメージ名（`name`） | 診断の対象そのもの |
| `details.company` / `product` / `description` / `signature.signer` / `known.*` / `serviceNames[]` | ソフトの作者が書く版情報・証明書・カタログ文 |

### 判断が割れたもの

- プロセスのイメージ名は残した。人が付けた exe 名は特定につながりうる。
- `details.serviceNames[]` は残した（svchost の中身が診断になる）。
- `details.description` / `product` / `company`（exe の版リソース）は残した。
- 所見の `args.*`（ドライブ名・プロセス名）は残した。
- NIC の GUID（`system.nics[].id`）は 0.7.8 で隠すことに変えた（0.7.7 までは残していた）。
- `hardware.board.details.system.skuNumber` は残した。機種（型番）を決める値で、1 台ごとには変わらない。OEM が SKU や version にシリアルを入れた場合は、内容除去では拾えず、そのまま残る（合成値で確かめた。実在の OEM がそうしているかは未確認）。
- `hardware.os.details.bootTimeUtc` は残した。アップタイムの診断に要り、他の PC と見分ける目的には弱い。
- live の disk の `id`（`PhysicalDriveN` の形: ディスク番号）と `name`（モデル名）は残した。
- 2 枚の GPU の所見 id は、LUID を `luid_<id>` にすると同じ文字になる。区別が要る所見でも、種類（`gpu.temperatureHigh`）と GPU 名（args）は残る。
- USB の root hub の `parentId` を隠したので、どのホストコントローラ（どの xHCI）の下かはレポートから読めなくなった。PCI の VEN/DEV を別のフィールドにする案は、収集側の改修が大きいので 0.7.8 ではやらない。
- 標準パスの判定（Windows / Program Files / ProgramData\Microsoft / AppData のみ）は推測。
- 電源プランの日本語は標準 4 つだけ。OEM のプランは隠す。
- `NT AUTHORITY` などは英語表記だけ。ローカライズされたアカウント名は隠れる。

### 機器固有の識別子（0.7.8）

1 台を他の 1 台から見分けられる値を、レポートに出る経路ごとに点検した。レポートは `pcmi report` の JSON と Markdown、GUI のレポートとコピー、MCP の `get_report` / `get_hardware` / `get_system_summary` で、すべて Redactor を通る。

| 値 | 扱い |
|---|---|
| SMBIOS のシリアル（system / baseboard / chassis）、メモリモジュールのシリアル、ストレージのシリアル、モニターの EDID シリアル | **既に隠れている**。キー名 `serialNumber`（`BlankKeys`）で、どこにあっても隠す |
| MAC アドレス、SSID、BSSID、IP、DNS | **既に隠れている**。キー名（`macAddress` / `ssid` / `bssid` / `ipAddresses` / `dnsServers`） |
| GPU の LUID（`gpus[].luid`、live の GPU id、所見 id の中、GPU の代わりの名前） | **0.7.8 で隠した**。パス 3 つ + 内容除去の LUID の形 |
| NIC の NetCfgInstanceId（`system.nics[].id`） | **0.7.8 で隠した**。パス |
| システム UUID、MachineGuid、プロダクトキー、ディスクの uniqueId（WWN/EUI） | **既に隠れている**（キー名 `uuid` / `machineGuid` / `productKey` / `uniqueId`）。いまのモデルにはこれらのフィールドは無い。後から入っても隠れる |
| 機種の SKU（`board.details.system.skuNumber`） | **残す**。機種を決める値 |
| メーカー・モデル・ベンダー名、プロセスのイメージ名、版リソース（company / product / description / version）、`signature.signer`、ドライバ版、OS 版、BIOS のメーカー・版・日付、USB の VID/PID とクラス | **残す**。診断の本体 |
| 資産タグ、Windows の ProductId / DigitalProductId / インストール ID、ボリュームのシリアルと GUID、ディスク / パーティションの GUID、GPU の UUID / シリアル、CPU の ID / シリアル（PPIN）、バッテリーのシリアル、USB のシリアルとデバイスインスタンス id、Bluetooth アドレス、HwProfile GUID、ドライバの一意 id、DeviceInstanceId | **そもそも集めない**（モデルの定義の確認。一部の項目は収集コードも読んだが、全項目の収集コードを確認したわけではない）。レポートのモデルにフィールドが無い。リフレクションの分類テストが、文字列（と、文字列として書かれる Guid）のフィールドが増えたら失敗するので、足されれば分類を迫られる |

**GUID の形による内容除去は入れなかった。** GUID の形の値は診断に要るものが多い。チェック履歴の `runId`（`get_check_history` が受け取る鍵）、パーティションの種類 GUID（Basic data など）、デバイスのクラス GUID は、どれも GUID の形で、隠すと履歴が引けなくなったり、パーティションの読み取りが壊れたりする。Windows* 診断ツールは伏せ字の前後を比べて変わった項目を「収集できなかった / 伏せた」に直すので、GUID を全部伏せるとそれらも黙って変わる。そこで、1 台に固有の GUID（NIC の id）は**パスで**隠した。MAC の形（`xx:xx:xx:xx:xx:xx`）は従来どおり内容除去が拾う。

`get_hardware_details` は項目の許可リストと HMAC のデバイス id を使う別の経路で、機器のインスタンス id の代わりに HMAC のデバイス id を使う。

### 対象外

- Windows* 診断 MCP ツール: 独自の常時伏せ字と項目の台帳を持つ。
- CLI の services / startup（`ServiceInfo` / `StartupItem` / `SessionInfo`）: レポートにも Redactor にも入らない。
- レポートのモデルに、プリンタ名・共有名・ウィンドウタイトル・タスクスケジューラ名は無い。
- `pcmi proc` と `pcmi perf`: 手元に出すだけで Redactor を通らない（MCP の `get_process` は通る）。

### 守る仕組み（テスト）

- `ReportRedactionClassificationTests`: リフレクションで全文字列フィールドを数え、この表に無いものがあると失敗する。表に古い項目が残っても失敗する。
- `ReportRedactionMarkerTests`: 人が付ける名前と、1 台に固有の識別子（シリアル・MAC・LUID・NIC の GUID・EDID シリアル）にマーカーを入れ、実際のコンバータを通して JSON・Markdown・MCP の各経路（`get_report` / `get_hardware` / `get_system_summary` は実サーバー経由）でマーカーが出ないことを確かめる。あわせて、メーカー・モデル・ドライバ版・VID/PID・イメージ名・署名者・パーティションの種類 GUID・`runId` が隠れないことも確かめる。
- `ReportFieldWalker` は、型が中身を言わない項目（`object` / `JsonElement` / `JsonNode`、ジェネリックでない `IEnumerable` / `IList` / `ICollection` / `IDictionary`、`[JsonConverter]` を持つ値型でない型・プロパティ）に出会うとその場で失敗する。`Guid` は文字列と同じ扱いで数える。

新しい文字列フィールドを足したら、まずこの表と上のテストの表に区分を書く。

---

## English

### Purpose

The output of `pcmi report`, the GUI report and the MCP tools is often pasted and shown to other people.
The Redactor must therefore leave neither free text that a person can name nor an identifier that tells one machine from another.
Every string field in the Collector / Contract models was counted and put into one of three classes.

| Class | Meaning | Handling |
|---|---|---|
| Hidden | A person can name it, or it is unique to one unit | Always `<redacted>`. An empty string stays empty |
| KeptWhenKnown | A stock value is useful for diagnosis, but a person may have set another | Kept only when it has a known shape, otherwise `<redacted>` |
| Kept | Fixed by hardware, firmware or Windows | Unchanged. Model, vendor and driver version are the diagnosis, so they are not hidden |

### Mechanism (existing ones, plus one new)

1. `SimpleRedactor.BlankedPaths`: hides by path in the JSON tree (suffix match, `[]` for arrays). A `Value<T>` wrapper's `value` is not a path segment. A hidden wrapper keeps its status and only its value becomes `<redacted>`.
2. Content-based removal: every string goes through the regexes for user name, PC name, home folder, IP, MAC and LUID shapes. There is no rule that looks for serial-number shapes (serials are hidden by field name).
3. New: `KeptWhenKnown` (path + predicate). The value, after content removal, is kept only if it matches a known shape. A wrapper's `value` shares the wrapper's path, so one check covers both the plain and the wrapped form.

MCP `get_report` does not go through `ReportBuilder.Prepare`; it only calls `RedactJson`.
That is why the live NIC name (`system.nics[].name`) is also in `BlankedPaths`.

Added in 0.7.8:

- `gpus[].luid`, `system.gpus[].id` and `system.nics[].id` joined `BlankedPaths` (see "Machine identifiers" below).
- The content pass gained **one shape: a LUID** (`luid_0x........_0x........`). A finding's id (`gpu.temperatureHigh:<GPU id>`) and the stand-in name of a GPU the driver gave no name carry the LUID text, so a path rule alone cannot close it. It becomes `luid_<id>`.
- **There is no content rule for GUID shapes.** The reason is in the "Machine identifiers" section.

### Classification table

#### Hidden

| Path | Evidence |
|---|---|
| `hardware.network[].details.description` | The connection name ("Alice's Wi-Fi"); the owner can rename it in Windows. **Added in 0.7.7** |
| `hardware.network[].name` | The setupapi device name (the adapter's model name). Already hidden in 0.7.6, and kept hidden (it is a model name, so this is protection of a conservative kind) |
| `summary.system.nics[].name` / `system.nics[].name` | Live NIC name (InterfaceAlias), which its owner renames; `details.description` is the same InterfaceAlias. **Added in 0.7.7** |
| `hardware.network[].ssid` / `macAddress` / `ipAddresses[]` / `dnsServers[]` | Identify the person's network and device |
| `hardware.storage[].volumes[].label` | A drive label a person typed |
| `hardware.audio[].name` / `details.adapter` | Windows builds the name from a Bluetooth / USB device name; renameable |
| `hardware.displays[].details.monitorName` | The EDID name descriptor (0xFC). It is the same value as `displays[].model`, which is kept, so hiding it protects nothing but does no harm; already hidden in 0.7.6, so kept hidden |
| `hardware.usb[].name` | USB product string (an iPhone is "Alice's iPhone") |
| `hardware.usb[].parentId` | The parent device's **name**: FriendlyName, else DeviceDesc, else BusReportedName, else "USB device". When the parent has a VID/PID, ` (VID_xxxx&PID_xxxx)` is appended; when it has not, ` on <the parent's own parent name>` is (a root hub's child reads `<hub name> on <controller name>`). A root hub's own `parentId` is just the host controller's name. It is not a device instance id. The renameable name of the parent's own `usb[].name` shows up in the child, so it is hidden too. **Added in 0.7.7** |
| `serialNumber` (board / chassis / system / displays / memory modules / storage, 6 places) | Unique to one unit |
| `hardware.gpus[].luid` / `summary.system.gpus[].id` / `system.gpus[].id` | The GPU's LUID (`luid_0x..._0x...`): the adapter's id for this boot, and the live GPU id is the same text. Not a name, but it points at one machine's card; model, vendor, PCI id and driver are what a diagnosis needs. **Added in 0.7.8** (with the LUID shape in the content pass) |
| `summary.system.nics[].id` / `system.nics[].id` | The NIC's NetCfgInstanceId (a GUID), made once for that card in that Windows install and never changed. Not a name, but it points at one machine. **Added in 0.7.8** (kept until 0.7.7) |
| `details.commandLine` (process) | May carry paths, user names, secrets |

#### Kept when known (added in 0.7.7)

| Path | Kept when | Evidence |
|---|---|---|
| `hardware.os.powerPlan` | Balanced / High performance / Power saver / Ultimate Performance (and the 4 Japanese names) | A custom plan is named by its owner or an OEM tool |
| `details.owner` (process) | `NT AUTHORITY\SYSTEM` / `LOCAL SERVICE` / `NETWORK SERVICE`, `NT SERVICE\*`, `Window Manager\DWM-n`, `Font Driver Host\UMFD-n`, or what was already turned into `<host>\<user>` / `<user>` | Another person's account name is hidden |
| `details.path` (process) | Under `X:\Windows\`, `X:\Program Files\`, `X:\Program Files (x86)\`, `X:\ProgramData\Microsoft\`, `%USERPROFILE%\AppData\`; a path with a `..` segment is never stock | Any other folder was named by a person |

#### Kept (main ones)

| Path | Evidence |
|---|---|
| `hardware.board.*` (manufacturer / product / BIOS / chassis / system strings, not serials) | Written by the board maker in SMBIOS / BIOS; this is the diagnosis |
| `hardware.cpu.*` | Model, vendor, socket from CPUID / SMBIOS |
| `hardware.gpus[].*` | Model, vendor, driver version, PCI ids |
| `hardware.displays[]` manufacturer / model / pnpId / resolutions | The monitor maker's EDID (the name descriptor, `monitorName`, holds the same value but is hidden separately) |
| `hardware.memory` module facts (not serials) | SMBIOS |
| `hardware.network[]` driverVersion / wifiBand / wifiStandard | Decided by the adapter |
| `hardware.os.*` (except powerPlan) | Windows edition, build, locale, boot time |
| `hardware.storage[]` model / firmware / driver / partitions / fileSystem / letter | The drive maker and Windows |
| `hardware.usb[]` vendorId / productId / class / location / service | Decided by the device and its driver |
| `hardware.audio[]` formFactor / state, `hardware.battery` chemistry / status | Windows enums / the battery |
| Every `schemaVersion`, SMART attribute names, drive model | Constants / the maker |
| Live disk id and name, gpu name, engines[].type, batteryState | Labels of measurements; the NIC name and id and the GPU id are hidden (table above). A disk id is a `PhysicalDriveN` label (the disk number), not a serial |
| Observation id / messageKey / args / evidence | A key plus measured numbers; args are drive and process names. A finding whose id carries a GPU LUID has it turned into `luid_<id>` by the content pass |
| A process's image name (`name`) | What a diagnosis is about |
| `details.company` / `product` / `description` / `signature.signer` / `known.*` / `serviceNames[]` | Version info, certificate and catalog text written by the software's author |

### Choices that could go either way

- Process image names are kept. A person-made exe name could identify them.
- `details.serviceNames[]` is kept (what a svchost hosts is the diagnosis).
- `details.description` / `product` / `company` (the exe's version resource) are kept.
- Observation `args.*` (drive and process names) are kept.
- The NIC GUID (`system.nics[].id`) became hidden in 0.7.8 (it was kept up to 0.7.7).
- `hardware.board.details.system.skuNumber` is kept. It says which model, not which unit; if an OEM puts a serial in the SKU or version, the content pass does not catch it and it stays (checked with synthetic values; whether any real OEM does this is not checked).
- `hardware.os.details.bootTimeUtc` is kept. Uptime diagnosis needs it, and it is a weak way to tell one PC from another.
- The live disk `id` (`PhysicalDriveN`: the disk number) and `name` (the model name) are kept.
- On a machine with two GPUs, the findings' ids both become the same text once the LUID is `luid_<id>`. A finding's kind (`gpu.temperatureHigh`) and the GPU name (in args) still tell them apart.
- Hiding the root USB hub's `parentId` means the report no longer says which host controller (which xHCI) a device sits under. A separate PCI VEN/DEV field was considered and not done in 0.7.8: it needs a collector change.
- The stock-path rule (only Windows / Program Files / ProgramData\Microsoft / AppData) is a guess.
- Only the 4 stock power plans are known in Japanese; OEM plans are hidden.
- `NT AUTHORITY` etc. are English only, so localized account names are hidden.

### Machine identifiers (0.7.8)

Every value that tells one machine from another was checked on every way the report is produced: the `pcmi report` JSON and Markdown, the GUI report and copy, and the MCP `get_report` / `get_hardware` / `get_system_summary`. All of them go through the Redactor.

| Value | Handling |
|---|---|
| SMBIOS serials (system / baseboard / chassis), memory module serial, storage serial, monitor EDID serial | **Already hidden**, by the key name `serialNumber` (`BlankKeys`) wherever it is |
| MAC address, SSID, BSSID, IP, DNS | **Already hidden**, by key name (`macAddress` / `ssid` / `bssid` / `ipAddresses` / `dnsServers`) |
| GPU LUID (`gpus[].luid`, the live GPU id, inside a finding id, a GPU's stand-in name) | **Hidden in 0.7.8**: three paths plus the LUID shape in the content pass |
| NIC NetCfgInstanceId (`system.nics[].id`) | **Hidden in 0.7.8**: path |
| System UUID, MachineGuid, product key, disk uniqueId (WWN/EUI) | **Already hidden** (key names `uuid` / `machineGuid` / `productKey` / `uniqueId`). The present models have no such fields; they would be hidden if added |
| Model SKU (`board.details.system.skuNumber`) | **Kept**: it names the model |
| Maker / model / vendor names, process image names, version resources (company / product / description / version), `signature.signer`, driver version, OS version, BIOS maker / version / date, USB VID/PID and class | **Kept**: the diagnosis itself |
| Asset tag, Windows ProductId / DigitalProductId / install id, volume serial and GUID, disk and partition GUID, GPU UUID / serial, CPU id / serial (PPIN), battery serial, USB serial and device instance id, Bluetooth address, HwProfile GUID, driver unique id, DeviceInstanceId | **Never collected** (checked in the model definitions; the collection code was read for some of these, not for all): the report models have no field for them. The reflection test fails when a string field (or a Guid, which is written as a string) is added, so adding one forces a class to be given |

**There is no content rule for GUID shapes.** Many GUID-shaped values are what a diagnosis needs: the check history's `runId` (the key `get_check_history` takes back), a partition's type GUID (Basic data and so on), a device class GUID. Hiding them would make a history entry impossible to look up or break the reading of partitions. The Windows* diagnostic tools compare the output before and after redaction and turn changed fields into "not collected / redacted", so masking every GUID would silently change those too. The one GUID that is unique to a machine, the NIC id, is therefore hidden **by its path**. MAC-shaped text (`xx:xx:xx:xx:xx:xx`) is still caught by the content pass as before.

`get_hardware_details` is a separate route with a key whitelist and HMAC device ids, and it uses HMAC device ids instead of device instance ids.

### Not covered

- The Windows* diagnostic MCP tools: they have their own always-on redaction and field catalog.
- CLI services / startup (`ServiceInfo` / `StartupItem` / `SessionInfo`): not in the report and not through the Redactor.
- The report models contain no printer name, share name, window title or scheduled-task name.
- `pcmi proc` and `pcmi perf`: they only print locally and do not go through the Redactor (the MCP `get_process` does).

### What keeps this true (tests)

- `ReportRedactionClassificationTests`: counts every string field by reflection and fails if one is missing from this table (or if the table keeps a stale entry).
- `ReportRedactionMarkerTests`: puts a marker in every person-nameable field and in every machine-unique identifier (serials, MAC, LUID, NIC GUID, EDID serial), built through the real converters, and checks no marker comes out of the JSON, Markdown and MCP paths (`get_report` / `get_hardware` / `get_system_summary` through the real server). It also checks that maker, model, driver version, VID/PID, image name, signer, a partition type GUID and a `runId` are not hidden.
- `ReportFieldWalker` fails on a field whose type does not say what it holds (`object` / `JsonElement` / `JsonNode`, a non-generic `IEnumerable` / `IList` / `ICollection` / `IDictionary`, a class or property with its own `[JsonConverter]` that is not a value type). A `Guid` is counted like a string.

When you add a string field, first give it a class here and in the test's table.

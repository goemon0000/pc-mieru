# 出力の伏せ字（Redactor）: 文字列フィールドの分類表

日本語が先、English follows below.

---

## 日本語

### 目的

`pcmi report`、GUI のレポート、MCP の出力は、貼り付けて人に見せることがある。
そのため Redactor が「人が名前を付けられる自由文」を残さないようにする。
Collector / Contract のモデルに出てくる文字列フィールドを全部数え、次の 3 つに分けた。

| 区分 | 意味 | 扱い |
|---|---|---|
| 隠す (Hidden) | 人が名付けられる、または 1 台に固有 | 常に `<redacted>` にする。空文字は空のまま |
| 既知なら残す (KeptWhenKnown) | 標準の値なら診断に要るが、人が付けた値もありうる | 既知の形のときだけ残す。それ以外は `<redacted>` |
| 残す (Kept) | ハードウェア・ファームウェア・OS が決める値 | そのまま。モデル名・ベンダー名・ドライバ版は診断の本体なので隠さない |

### 仕組み（既存のものを使う。新しいのは 1 つだけ）

1. `SimpleRedactor.BlankedPaths`: JSON の木のパス（末尾一致、`[]` は配列）で隠す。`Value<T>` の `value` はパスの一部に数えない。隠した `Value` は status を残し、値だけ `<redacted>` にする。
2. 内容による除去: すべての文字列に、ユーザー名・PC 名・ホームフォルダ・IP・シリアル風の並びの正規表現をかける（これまでと同じ）。
3. 新規: `KeptWhenKnown`（パス + 判定）。内容除去のあとの文字が既知の形に合うときだけ残す。`Value<T>` の `value` は包みと同じパスなので、1 か所の判定で素の文字列にも包みにも効く。

MCP の `get_report` は `ReportBuilder.Prepare` を通らず `RedactJson` だけを呼ぶ。
そのため live の NIC 名（`system.nics[].name`）も `BlankedPaths` に入れた。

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
| `hardware.usb[].parentId` | 親デバイスの**名前**（hub の BusReportedName / DeviceDescription / FriendlyName）に VID/PID を添えた文。デバイスインスタンス id ではない。親の `usb[].name` と同じ値が子に出るので同じく隠す。**0.7.7 で追加** |
| `serialNumber`（board / chassis / system / displays / memory modules / storage の 6 か所） | 1 台に固有 |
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
| live の disk / gpu の id と name、nic の id（GUID）、batteryState | 計測値の名札。NIC の name は隠す（上の表） |
| 所見（observations）の id / messageKey / args / evidence | キー + 計測数値。args はドライブ名・プロセス名 |
| プロセスのイメージ名（`name`） | 診断の対象そのもの |
| `details.company` / `product` / `description` / `signature.signer` / `known.*` / `serviceNames[]` | ソフトの作者が書く版情報・証明書・カタログ文 |

### 判断が割れたもの

- プロセスのイメージ名は残した。人が付けた exe 名は特定につながりうる。
- `details.serviceNames[]` は残した（svchost の中身が診断になる）。
- `details.description` / `product` / `company`（exe の版リソース）は残した。
- 所見の `args.*`（ドライブ名・プロセス名）は残した。
- NIC の GUID（`system.nics[].id`）は残した。
- 標準パスの判定（Windows / Program Files / ProgramData\Microsoft / AppData のみ）は推測。
- 電源プランの日本語は標準 4 つだけ。OEM のプランは隠す。
- `NT AUTHORITY` などは英語表記だけ。ローカライズされたアカウント名は隠れる。

### 対象外

- Windows* 診断 MCP ツール: 独自の常時伏せ字と項目の台帳を持つ。
- CLI の services / startup（`ServiceInfo` / `StartupItem` / `SessionInfo`）: レポートにも Redactor にも入らない。
- レポートのモデルに、プリンタ名・共有名・ウィンドウタイトル・タスクスケジューラ名は無い。
- `pcmi proc` と `pcmi perf`: 手元に出すだけで Redactor を通らない（MCP の `get_process` は通る）。

### 守る仕組み（テスト）

- `ReportRedactionClassificationTests`: リフレクションで全文字列フィールドを数え、この表に無いものがあると失敗する。表に古い項目が残っても失敗する。
- `ReportRedactionMarkerTests`: 人が付ける名前にマーカーを入れ、JSON・Markdown・MCP の各経路でマーカーが出ないことを確かめる。

新しい文字列フィールドを足したら、まずこの表と上のテストの表に区分を書く。

---

## English

### Purpose

The output of `pcmi report`, the GUI report and the MCP tools is often pasted and shown to other people.
The Redactor must therefore not leave free text that a person can name.
Every string field in the Collector / Contract models was counted and put into one of three classes.

| Class | Meaning | Handling |
|---|---|---|
| Hidden | A person can name it, or it is unique to one unit | Always `<redacted>`. An empty string stays empty |
| KeptWhenKnown | A stock value is useful for diagnosis, but a person may have set another | Kept only when it has a known shape, otherwise `<redacted>` |
| Kept | Fixed by hardware, firmware or Windows | Unchanged. Model, vendor and driver version are the diagnosis, so they are not hidden |

### Mechanism (existing ones, plus one new)

1. `SimpleRedactor.BlankedPaths`: hides by path in the JSON tree (suffix match, `[]` for arrays). A `Value<T>` wrapper's `value` is not a path segment. A hidden wrapper keeps its status and only its value becomes `<redacted>`.
2. Content-based removal: every string goes through the regexes for user name, PC name, home folder, IP and serial-like runs (unchanged).
3. New: `KeptWhenKnown` (path + predicate). The value, after content removal, is kept only if it matches a known shape. A wrapper's `value` shares the wrapper's path, so one check covers both the plain and the wrapped form.

MCP `get_report` does not go through `ReportBuilder.Prepare`; it only calls `RedactJson`.
That is why the live NIC name (`system.nics[].name`) is also in `BlankedPaths`.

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
| `hardware.usb[].parentId` | The parent device's **name** (hub BusReportedName / DeviceDescription / FriendlyName) plus its VID/PID; not a device instance id. The same value as the parent's `usb[].name` shows up in the child, so it is hidden too. **Added in 0.7.7** |
| `serialNumber` (board / chassis / system / displays / memory modules / storage, 6 places) | Unique to one unit |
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
| Live disk / gpu ids and names, NIC id (GUID), batteryState | Labels of measurements; the NIC name is hidden (table above) |
| Observation id / messageKey / args / evidence | A key plus measured numbers; args are drive and process names |
| A process's image name (`name`) | What a diagnosis is about |
| `details.company` / `product` / `description` / `signature.signer` / `known.*` / `serviceNames[]` | Version info, certificate and catalog text written by the software's author |

### Choices that could go either way

- Process image names are kept. A person-made exe name could identify them.
- `details.serviceNames[]` is kept (what a svchost hosts is the diagnosis).
- `details.description` / `product` / `company` (the exe's version resource) are kept.
- Observation `args.*` (drive and process names) are kept.
- The NIC GUID (`system.nics[].id`) is kept.
- The stock-path rule (only Windows / Program Files / ProgramData\Microsoft / AppData) is a guess.
- Only the 4 stock power plans are known in Japanese; OEM plans are hidden.
- `NT AUTHORITY` etc. are English only, so localized account names are hidden.

### Not covered

- The Windows* diagnostic MCP tools: they have their own always-on redaction and field catalog.
- CLI services / startup (`ServiceInfo` / `StartupItem` / `SessionInfo`): not in the report and not through the Redactor.
- The report models contain no printer name, share name, window title or scheduled-task name.
- `pcmi proc` and `pcmi perf`: they only print locally and do not go through the Redactor (the MCP `get_process` does).

### What keeps this true (tests)

- `ReportRedactionClassificationTests`: counts every string field by reflection and fails if one is missing from this table (or if the table keeps a stale entry).
- `ReportRedactionMarkerTests`: puts a marker in every person-nameable field and checks no marker comes out of the JSON, Markdown and MCP paths.

When you add a string field, first give it a class here and in the test's table.

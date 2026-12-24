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
2. 内容による除去: すべての文字列に、ユーザー名・PC 名・ホームフォルダ・IP・MAC・LUID などの形の正規表現をかける。この正規表現には、シリアル番号の形を探すものは無い（シリアルは欄の名前で隠す）。型番の欄に写ったシリアルは次の 2 つで拾う。ただし「レポート全体を走査してシリアルらしい文字列を探す」処理ではない。
   - **写しの突き合わせ**（`SerialMatcher`）: 隠す前に、同じレポートの `serialNumber` / `uniqueId` の値を集め、他の文字列欄がそれと同じ、またはそれを含むなら、その部分を `<redacted>` にする。
   - **形の規則**: 型番を入れる 4 つの欄（`SerialShapedPaths`）だけ、シリアルの形の単語を `<redacted>` にする。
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
| `hardware.board.*`（manufacturer / product / BIOS / chassis / system の各文字列。シリアルを除く） | SMBIOS / BIOS に製造元が書く。診断の本体。ただし product / revision / biosVersion と、`hardware.memory.modules[].partNumber` は、同じレポートのシリアルの写しなら、その部分を伏せる（写しの突き合わせ。下の「シリアルの写し」）。シリアルと無関係な値は残る |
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
- `hardware.board.details.system.skuNumber` は残す。機種（型番）を決める値で、1 台ごとには変わらない。ただし OEM が SKU や version にシリアルを入れた場合に備え、写しの突き合わせと形の規則を足した（下の「シリアルの写し」）。実在の OEM がそうしているかは未確認で、合成値でだけ確かめた。
- 形の規則は 4 つの欄（SKU・system の version・system の family・chassis の version）にだけかけた。BIOS の版、メモリの部品番号、基板の product は、英数字の長い単語が正しい値なので（`N3HET84W (1.84 )`、`M378A1K43DB2-CTD`、`21HD00FJJP`）、形の規則をかけると壊れる。この 3 つ（と他のすべての文字列欄）には写しの突き合わせだけがかかる。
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
| 機種の SKU（`board.details.system.skuNumber`） | **残す**。機種を決める値。ただしシリアルの写し・シリアルの形の単語は伏せる（下の「シリアルの写し」） |
| メーカー・モデル・ベンダー名、プロセスのイメージ名、版リソース（company / product / description / version）、`signature.signer`、ドライバ版、OS 版、BIOS のメーカー・版・日付、USB の VID/PID とクラス | **残す**。診断の本体 |
| 資産タグ、Windows の ProductId / DigitalProductId / インストール ID、ボリュームのシリアルと GUID、ディスク / パーティションの GUID、GPU の UUID / シリアル、CPU の ID / シリアル（PPIN）、バッテリーのシリアル、USB のシリアルとデバイスインスタンス id、Bluetooth アドレス、HwProfile GUID、ドライバの一意 id、DeviceInstanceId | **そもそも集めない**（モデルの定義の確認。一部の項目は収集コードも読んだが、全項目の収集コードを確認したわけではない）。レポートのモデルにフィールドが無い。リフレクションの分類テストが、文字列（と、文字列として書かれる Guid）のフィールドが増えたら失敗するので、足されれば分類を迫られる |

### シリアルの写し（型番の欄に入ったシリアル）

OEM によっては、型番を入れる欄（SKU・version・family・product・BIOS の版・メモリの部品番号）にシリアルが書かれる。欄名での隠しは `serialNumber` にしか効かないので、次の 2 つを足した。どちらも「隠しすぎてよい」側に倒してある。

**1. 写しの突き合わせ（全文字列欄・JSON・Markdown・MCP の木）**

- 同じレポートの `serialNumber` / `uniqueId`（素の文字列も `Value<T>` の包みも）の値を集める。`eui.` / `naa.` の接頭辞は外して中身で突き合わせる。
- 集めた値を、他のすべての文字列欄（配列の要素、`Value<T>` の `source` / `detail` を含む）から探し、同じ、または含むなら、その部分だけ `<redacted>` にする（周りの文字は残る）。大文字小文字は区別せず、文字の間の空白・`-`・`_`・`.` はあってもなくても一致する。
- 下限: 英数字だけにして 6 文字未満、数字だけで 8 文字未満、文字の種類が 3 未満（`00000000`）は突き合わせない。`1`・`0`・`N/A` で正しい欄が壊れないため。
- **数字を 1 つも含まない値は、シリアルがその値でも突き合わせの元にしない**（`Default`・`Unspecified`・`Standard`・`Notebook`・`Desktop`・`Samsung`・`Kingston`・`Microsoft`・`Generic` など。突き合わせると `Default string` や `Samsung SSD 990 PRO` の欄が壊れる）。文字だけの本物のシリアルは伏せられなくなる（下の限界）。
- 数字を含む「未記入」の定型も外す: `SerNum0`、`16843009`（EDID の `0x01010101`）、`12345678`、`01234567`、`1234567890`、`0123456789ABCDEF` など。`To Be Filled By O.E.M.`、`Default string`、`Not Specified`、`Not Provided`、`Not Defined`、`Fill By OEM` を含む値も外す。
- Markdown は木を持たないので、レポートの木からシリアルを読み、最終のテキストに同じ突き合わせをかける。木の突き合わせは呼び出しごとに作り、前の呼び出しのシリアルを覚えない。
- **GUI のテキストコピー**（ハードウェア画面の「コピー」）: 伏せた木から表示用の行を作るとき、画面の静的な詳細（基板の product / revision / BIOS の版、メモリの部品番号。木には無い）を戻す。戻したあとの最終のテキストに、元の木のシリアルで同じ突き合わせをかける（`HardwarePage.BuildCopyText`）。JSON のコピーは木だけなので木の突き合わせで足りる。
- **MCP `get_hardware_details`**: 詳細のページは許可リストの型番の欄だけで、`serialNumber` を持たないので、ページからは写しを探せない。シリアルは、そのページを作った**ファームウェア（SMBIOS）の読み取り結果**から取る（type 1・2・3 の 0x07、type 4 の 0x20、type 17 の 0x18）。この読み取りは cpu（静的）・メモリ・基板のページがもともと使っているもので、ページを作った時点で済んでいる。**追加の読み取りも待ちも無い**ので、ページの応答時間と、除外の振る舞い（読みが遅い・失敗するときのページ）は従来のままになる。ツールがページの全文字列（`deviceId` と `kind` を除く）に同じ突き合わせをかける。
  - ファームウェアの読み取りが取れない・読めないとき（失敗・例外）は、**突き合わせ無しで通さず、そのページの文字列の値を全部 `<redacted>` にする**（数値・真偽値は残る。cpu のページでファームウェア由来なのは `socket` だけなので、`socket` だけ）。通すより隠す側に倒してある。
  - ストレージ・ディスプレイのシリアルは、このページの写しの元にしない（読み取りを足さないための代わり。下の限界）。GPU のページと cpu の live のページはファームウェアの文字列を持たないので、突き合わせない（0.7.8 と同じ）。
- 突き合わせの 1 回が 2 秒を超えたら（異常に長い文字列）、その文字列は全体を `<redacted>` にする（通すより隠す）。
- **文字だけのシリアルの全体一致**: シリアルが文字だけ（数字なし）でも、6 文字以上・文字の種類が 3 以上で、メーカー名・「未記入」の定型（`Samsung`・`Default`・`Desktop` など）でなければ、**次の 5 つの欄の値の全体**が（大文字小文字・区切り `-` `_` `.` 空白を無視して）そのシリアルと同じとき、その欄を `<redacted>` にする。5 つの欄は形の規則の 4 つ（`skuNumber`・`system.version`・`system.family`・`chassis.version`）と基板の product。JSON と Markdown（基板の product は Markdown に印字される）にかかる。`Board ZQKMXPWRTV` のように一部だけ同じ場合、他の欄（BIOS の版・部品番号・revision）は伏せない（単語を切り取ると `Default string` のような欄が壊れるため）。GUI のテキストコピーと MCP の詳細ページには、この規則をかけない。
- 効かない場合: そのレポートにシリアルが無い・下限で外れた・欄に写されたシリアルが別の綴りに変えてある場合。

**2. 形の規則（4 つの欄だけ）**

対象は `hardware.board.details.system.skuNumber`、`system.version`、`system.family`、`chassis.version`。欄の中の単語（空白、括弧、引用符、`,` `;` `:` `=` で区切る）ごとに、次のどれかに当たれば単語を `<redacted>` にする。単語に `_` `.` `#` `/` `+` や英数字とハイフン以外の文字があれば型番として残す。

- ハイフンで区切った 1 つの塊が 8 文字以上で、文字と数字の両方を含む（`PF2ABCDE`、`5CD1234XYZ`、`C02XK1ABJG5H`、`SN-9X7K2M4P-0042`）
- ハイフンが 2 つ以上、英数字が全部で 12 文字以上、数字を含む（`AB12-CD34-EF56`）
- 数字だけで 10 文字以上（`20240101` のような日付は残る）

| 欄の値 | 結果 |
|---|---|
| `PF2ABCDE` / `5CD1234XYZ` / `C02XK1ABJG5H` / `SN-9X7K2M4P-0042` | `<redacted>` |
| `Lenovo PF2ABCDE` / `SN: C02XK1ABJG5H (rev A)` / `SN=PF2ABCDE` | 単語だけ `<redacted>`（`Lenovo <redacted>`、`SN=<redacted>`） |
| `ThinkCentre M920q` / `Z840` / `PRIME B550-PLUS` / `Surface_Laptop_4_1950` / `8TJ88EA#ABJ` / `SF314-58` / `2.4.0` / `SKU` | 残る |
| 他の欄の `21HD00FJJP` / `F13` / `ASUS 3801` / `N3HET84W (1.84 )` / `M378A1K43DB2-CTD` / `CT16G4DFRA32A.M16FP`（形の規則はかからない） | 残る（そのレポートのシリアルと同じ値でなければ） |

限界と推測:

- 隠しすぎる例: 4 つの欄に入る `NP930XED-KA2US` のような長い型番（実在の PC の SKU 欄にある形）は伏せる。4 つの欄に `21HD00FJJP` が入った場合も伏せる（Lenovo の型番は product 欄に入り、形の規則の対象外）。
- 隠れない例: 7 文字の Dell サービスタグのような短いシリアルは、形の規則では拾えない（写しの突き合わせでだけ拾う）。BIOS の版・部品番号・product に、そのレポートのシリアルと無関係に入ったシリアルの形は残る。
- 隠れない例（文字だけのシリアル）: 数字を含まないシリアルは写しの突き合わせの元にしないので、5 つの欄の値の全体と同じとき（上の「全体一致」）を除き、別の欄や、欄の一部に写されても伏せない（欄の一部に文字だけのシリアルが入った値は、どの出力でも残る。そろっている）。形の規則も数字が無い単語は拾わない。
- 出力の経路（0.7.10 で 1 本にした）: 全体一致・形の規則・写しの突き合わせは、`SerialMatcher.ScrubField`（パスと値を受け取る 1 つの入口）を通る。通る出力は、報告書の JSON（`SimpleRedactor` の木の走査）、報告書の Markdown（基板の product。`ScrubField` そのものではなく、同じ規則を 2 つの部品で当てる: 全体一致は `IsWholeValueAt`、写しの切り取りは `Apply`）、MCP `get_hardware_details`（欄ごとの値。パスは `<カテゴリ>.<欄>`）、GUI のテキストコピー（木を伏せた後に戻す静的な詳細）、PartsShare の「型番だけコピー」（型番の文字列を出す前）の 5 つ。MCP `get_hardware` は木そのものを `SimpleRedactor` の走査で伏せる経路で、カテゴリを指定したときのシリアルの元は下の別の項に書く。「全体一致は JSON と Markdown だけ」という 0.7.9 の限界は取り下げた。規則は足していない（5 つの欄の全体一致・形の規則・写しの突き合わせだけ）。照合は `RedactionRouteParityTests` / `HardwareCopyRouteParityTests` が、同じ合成値の表（`tests/Shared/RedactionCases.cs`）から出力ごとに「伏せた / 残した」を読んで突き合わせる。
- 出力ごとに見える欄が違う: MCP の `get_hardware_details` に出るのは基板の product だけで、SKU・version・family・chassis version は出ない（Markdown も SKU 等は印字しない）。GUI のテキストコピーは基板の product を静的な詳細として戻す。そのため 5 つの欄のうち、どの出力でも見える欄に対して判定がそろう。
- 隠れない例（`get_hardware_details` の元。表の「例外」行）: ストレージ・ディスプレイのシリアルは、このツールのページの写しの元にしない（読み取りを足さないため。シリアルの元は SMBIOS の type 1・2・3・4・17 だけ）。ページにストレージ・ディスプレイの欄は無く、この 2 つのシリアルがメモリ・基板の欄に写される場合は取りこぼす（同じ合成値で、報告書は伏せ、MCP は残す。表に明示の例外として載せ、テストが「例外の注記がある行と出力が食い違う行が一致する」ことを確かめる）。ファームウェアの文字列を持たない GPU のページと cpu の live のページは突き合わせない。
- MCP `get_hardware` をカテゴリ指定で呼ぶ経路（0.7.10 の修正。確かめた事実）: カテゴリを指定すると木にはそのカテゴリだけがあり、他のカテゴリにあるシリアルが木に無いので、別のカテゴリのシリアルを写した値（例: 基板の product にストレージのシリアル、メモリの部品番号に基板のシリアル）が伏せられなかった。いまは、シリアルを持つカテゴリ（基板・メモリ・ストレージ・ディスプレイ。`SerialMatcher.HardwareSerialCategories`）のうち、指定したもの以外を読み、そのシリアルも突き合わせの元に足す（`SerialMatcher.WithSerialsFrom`。足した木は伏せの元になるだけで、出力には出ない）。GPU・CPU・ネットワーク・音声・USB・バッテリー・OS はレポートの木にシリアルの欄が無いので読まない（GPU は読みにセンサーホストの待ちが入る）。リフレクションのテストが、モデルの `SerialNumber` / `UniqueId` を持つカテゴリが一覧から漏れると赤になる。合成値で、基板の product にストレージのシリアル（数字あり）・メモリのシリアル（文字だけ）・ストレージのシリアル（文字だけ）、メモリの部品番号に基板・システム・ストレージのシリアルを写した 4 つの型で、全体の木と同じく伏せられることを実際の MCP サーバー経由で確かめた（表の `McpGet` の列）。
  - 失敗・待ちすぎのときは全部を伏せる（fail-closed。`get_hardware_details` と同じ向き）: 他のカテゴリの読み取りのどれかが例外を投げる、または 8 秒（`McpTools.SerialReadLimit`。テストでは差し替えられる）以内に戻らないと、その応答の文字列の値を全部 `<redacted>` に置き換え（木の形とキーはそのまま）、最上位の `redactionNote` に 1 つだけ注記を付ける（読めなかったカテゴリの名前は書くが、例外のメッセージは入れない）。呼び出し自体は失敗にしない。例外を飲み込んで続ける（fail-open）と、例外のメッセージにシリアルが入る場合や、写しが伏せられないまま出る。`category=all` は木が全部そろうので読み足さない。
  - 例外・エラー文の扱い（1 つにそろえた）: MCP のエラー応答（`isError`）の文は、例外の型名だけにした（メッセージは捨てる）。以前は `型名: メッセージ` を返しており、メッセージにシリアルが入る例外（`InvalidOperationException: storage read failed STG9X7K2M4P`）は、集めたシリアルとの突き合わせを通らずに出た。履歴ツールの 2 か所も同じ。指定カテゴリ自身の読み取りの失敗も、他のツールの失敗も、型名だけ（`McpHardwareSerialReadTests`）。
  - 代償（実機で測った、3 回の中央値。最初の 1 回だけ。0.7.9 → 0.7.10）: 基板・メモリ・cpu は約 72〜83 ms が約 104〜108 ms（+約 25〜35 ms。ストレージとディスプレイの初回の読み取りの分）、GPU は約 1150 ms が約 1206 ms、`all` は読み足さないので同じ（約 1170 と約 1233 の差は測定のばらつき）。他のカテゴリの読み取りは指定カテゴリの読み取りと同時に始めるので、遅れるのは最も遅い 1 つの分で、足し算ではない（読み取りを後ろに続けていた版では、基板が約 153 ms、GPU が約 1262 ms だった）。2 回目以降はプロバイダーが読んだ値を持つので変わらない（board 約 2〜4 ms）。`--no-redact` のときは他のカテゴリを読まない（伏せないので元が要らない。テストで 0 回を確かめる）。
  - 直せない部分（限界）: 協調しない読み取り（例: 止まった USB 機器にぶら下がった読み取り）は、8 秒の上限で応答を fail-closed に切り替えるだけで、読み取りそのものは裏に残りうる（取り消しに応じないため）。呼び出し全体にかける上限（ツール全体の `WaitAsync`）は今回入れていない（改善案）。指定カテゴリ自身の読み取りが止まる場合は、これまでどおり呼び出し全体の 45 秒の上限に頼る。CPU のシリアル（SMBIOS type 4）はレポートの木に欄が無いので、元になるのは MCP `get_hardware_details` のページだけ。値の状態（拒否・タイムアウト）で返るときは、その分のシリアルが伏せの元に足されないだけ。
  - 実機では、`category=board` / `memory` / `storage` / `display` の各セクションが、`all` のそのセクションと（伏せた後で）完全に同じになることを確かめた（この PC に、別のカテゴリへ写されたシリアルがあるわけではないので、漏れの有無の確認ではなく、読み取りと伏せが実機で壊れていないことの確認）。2 回目の修正の後の実機の確認は、初回の応答時間と `redactionNote` が出ないこと（測定した全呼び出しで 0 件）まで。
- 実機では確かめていないこと: この PC の実機には文字だけのシリアルが無い（合成値とコードの読みからの判断）。 例外・待ちすぎの経路は合成値と差し替えた読み取りでだけ確かめた（実機で読み取りを失敗させたり、止まった USB 機器を付けたりはしていない）。
- CPU のシリアル（SMBIOS type 4）が写しの元になるのは MCP の `get_hardware_details` のページだけ。報告書・GUI の木には CPU のシリアルの欄が無い。
- 設定コードの出力（`pcmi parts --code`、GUI の BuildCodeDialog、`WindowsBuildReaders` が読む基板の Product とメモリの PartNumber）は、この突き合わせを通らない（コードに入る型番の文字列はあの経路で読んだまま）。ここで伏せる対象にしていない。
- PartsShare（確かめた事実。合成値で再現）: 同じ型番のモジュールを束ねる処理は伏せる前に行うので、型番がシリアルの写しだけ違う 2 枚のメモリは 2 行のまま、伏せた後に同じ `PN-<redacted>`（count は各 1）の 2 行になる。CPU は、名前とベンダーが両方伏せられても CPUID だけの行が残る（名前がシリアルと同じという作った場合）。どちらも漏れではなく見た目の問題で、直していない。
- 隠しすぎる例（1 行ずつ）: 数字 8 桁のシリアルは、同じ数字の並び（区切りを挟んでよい）の `biosDate`（`2025-10-01` と `20251001`）も伏せる。モデル名の頭と同じ文字列がシリアルのとき（例: シリアルが `X670E1234` で、モデルが `X670E1234 PRO`）は、モデル名のその部分が伏せられる。
- PartsShare の「型番だけコピー」は 0.7.10 で対象に入れた（以前は対象外）。出す前に各文字列へ `ScrubField` をかけ、全体が伏せられる文字列は出さず（null）、一部だけ切られるものは `<redacted>` を残す。シリアルは同じハードウェア情報の木から集める。
- 隠れない例（わざと変えた綴り）: 全角の英数字、ゼロ幅の文字を挟んだもの、形の規則の対象欄で `.` `_` `/` を挟んだもの（`PF2.ABCDE`、`PF2_ABCDE`、`PF2/ABCDE`。形の規則は `_` `.` `/` のある単語を型番とみなして残す）、8 文字未満ずつのハイフンの連なり（`PF2A-BCDE-F`。ハイフンは 2 つだが 12 文字未満）は伏せない。写しの突き合わせは、文字の間の空白・`-`・`_`・`.` を 1 つまで許すが、全角・ゼロ幅・2 つ以上の区切りには効かない。これらは直さない（推測でこれ以上広げると型番を壊し始めるため）。
- 8 文字・10 文字・12 文字の閾値は、手元の PC と合成値に合わせた推測。実在の OEM の SKU / version の書き方は調べていない（Web の情報も見ていない）。
- この 2 つはどちらも、レポートの全文字列を走査してシリアルらしい文字列を探す処理ではない。形の規則は 4 つの欄だけ、写しの突き合わせは同じレポートのシリアルの値だけを見る。
- `redact:false` では何も変わらない（`Redactor` が無効のとき、どちらも動かない）。

**GUID の形による内容除去は入れなかった。** GUID の形の値は診断に要るものが多い。チェック履歴の `runId`（`get_check_history` が受け取る鍵）、パーティションの種類 GUID（Basic data など）、デバイスのクラス GUID は、どれも GUID の形で、隠すと履歴が引けなくなったり、パーティションの読み取りが壊れたりする。Windows* 診断ツールは伏せ字の前後を比べて変わった項目を「収集できなかった / 伏せた」に直すので、GUID を全部伏せるとそれらも黙って変わる。そこで、1 台に固有の GUID（NIC の id）は**パスで**隠した。MAC の形（`xx:xx:xx:xx:xx:xx`）は従来どおり内容除去が拾う。

`get_hardware_details` は項目の許可リストと HMAC のデバイス id を使う別の経路で、機器のインスタンス id の代わりに HMAC のデバイス id を使う。ページに写しの突き合わせをかける点は上に書いた。

### 対象外

- Windows* 診断 MCP ツール: 独自の常時伏せ字と項目の台帳を持つ。
- CLI の services / startup（`ServiceInfo` / `StartupItem` / `SessionInfo`）: レポートにも Redactor にも入らない。
- レポートのモデルに、プリンタ名・共有名・ウィンドウタイトル・タスクスケジューラ名は無い。
- `pcmi proc` と `pcmi perf`: 手元に出すだけで Redactor を通らない（MCP の `get_process` は通る）。

### 守る仕組み（テスト）

- `ReportRedactionClassificationTests`: リフレクションで全文字列フィールドを数え、この表に無いものがあると失敗する。表に古い項目が残っても失敗する。
- `ReportRedactionMarkerTests`: 人が付ける名前と、1 台に固有の識別子（シリアル・MAC・LUID・NIC の GUID・EDID シリアル）にマーカーを入れ、実際のコンバータを通して JSON・Markdown・MCP の各経路（`get_report` / `get_hardware` / `get_system_summary` は実サーバー経由）でマーカーが出ないことを確かめる。あわせて、メーカー・モデル・ドライバ版・VID/PID・イメージ名・署名者・パーティションの種類 GUID・`runId` が隠れないことも確かめる。
- `SerialLookalikeTests`: 写しの突き合わせ（大文字小文字・区切り・短い値・定型・数字の無い値・メーカー名・`uniqueId`・配列・呼び出しをまたいで覚えない・`redact:false`・タイムアウトで全体を隠す）と、形の規則の表（シリアルの形は伏せ、型番・版・部品番号は残す。`SN=` の形を含む）、形の規則の対象が 4 つの欄だけであること。
- `HardwareCopyEchoTests`（Gui.Tests）: GUI のテキストコピーが戻す静的な詳細（product / revision / biosVersion / partNumber）にシリアルの写しがあっても出ないこと、関係の無い値は残ること、`redact:false` で変わらないこと。
- `McpHardwareDetailsEchoTests`: 実際の `HardwareDetailReader` と実際の MCP サーバーを通して、`get_hardware_details` で SMBIOS の type 1・2・3・4・17 のシリアルを欄ごとに別の値にして、それぞれの写し（基板の biosVersion / product / revision、cpu の socket、メモリの部品番号）が出ないこと（元を 1 つ外すと、その行だけ赤になる）、他の欄・他のモジュールの部品番号は残ること。ハードウェア読み取り（遅い 12 秒・取り消せない `Sleep`・同期の例外・非同期の例外）があっても、ページの形と応答時間（5 秒未満）が速い読み取りと変わらないこと（ページの外で読むと赤になる）。ファームウェアの突き合わせ元が作れない・読み取りが失敗したときに、文字列の値が全部 `<redacted>` になること。
- `RedactionRouteParityTests`（Cli.Tests）と `HardwareCopyRouteParityTests`（Gui.Tests）: 同じ合成値の表（`tests/Shared/RedactionCases.cs`。数字ありのシリアルの全体・一部、文字だけのシリアルの全体・一部、メーカー名、`Default string`、6 文字未満、機種名、SKU・version・family・chassis version・メモリの部品番号の各欄）から、報告書の JSON・Markdown、MCP `get_hardware_details`、MCP `get_hardware`（その欄のカテゴリだけを指定）、GUI のテキストコピーが「伏せた / 残した / 出ない」の判定でそろうことを確かめる（`get_hardware` は例外を認めず、報告書の JSON と同じ判定でなければならない。元を指定カテゴリだけの木に戻すと赤になる）。4 つの欄の伏せた後の文字列そのもの（`Rev XZQ7KMXPWRTVX b` が `Rev <redacted> b` になること）も確かめ、形の規則と写しの切り取りの順を入れ替えると赤になる（シリアルの置き場を変えた機械との差で読むので、シリアルの欄自体は判定に混ざらない）。ストレージ・ディスプレイのシリアルが MCP の元に無い限りは、表の例外の行として明示し、例外の行と出力が食い違う行が一致することも確かめる。共通の入口 `ScrubField` を壊すと赤になる。
- `McpHardwareSerialReadTests`（Cli.Tests）: 実際の MCP サーバーに読み取りの数と失敗を差し替えられる読み取りを付け、指定カテゴリ（基板・メモリ・cpu・gpu）× 失敗するカテゴリ（ストレージの `InvalidOperationException`、ディスプレイの `Win32Exception`。どちらのメッセージにもシリアルが入る）で、応答にシリアルもメッセージも出ず、文字列の値が全部 `<redacted>` で、`redactionNote` がちょうど 1 つあること。戻ってこない読み取り（上限 0 と、手で解放する `TaskCompletionSource`。時間待ちは入れない）でも同じこと。他のカテゴリの読み取りが指定カテゴリの読み取りと同時に始まること、`--no-redact` で他のカテゴリを 1 回も読まないこと、通常は他のカテゴリを 1 回ずつ読むこと、`all` で読み足さないこと、エラー文が型名だけであること。例外を飲み込んで続ける変異・注記を外す変異・読み取りを直列にする変異・`--no-redact` でも読む変異・上限を外す変異・エラー文にメッセージを戻す変異で、それぞれ赤になる。
- `SerialLookalikeTests` に、空の判定（数字なしのシリアルだけでも空と見なさない）と、`ScrubField` が `SimpleRedactor` の走査と同じ答えを返すことを足した。`PartsShareHardeningTests` に、型番だけコピーにシリアルが出ないことと、機種名は出ることを足した（あわせて、型番の写しだけ違う 2 枚のメモリが同じ文字の 2 行になること・名前とベンダーが伏せられた CPU に CPUID だけの行が残ることを、既知の限界として固定した）。
- `SerialLookalikeTests` に文字だけのシリアルの全体一致の表（5 つの欄・小文字・区切り・包み・一部だけ同じ・他の欄・メーカー名・短い値・`redact:false`）を、`ReportRedactionMarkerTests` に基板の product の全体一致（JSON と Markdown）を足した。
- `ReportRedactionMarkerTests` に、SKU / version / family / chassis version のシリアルの形と、型番の欄に写したシリアルを足した。JSON・Markdown・MCP の木・実 MCP の各経路で出ないことを確かめる。規則を無効にすると、これらが赤になる。機種名らしい SKU（`Z840 Workstation`）が JSON に残ることも確かめる（Markdown は SKU を印字しない）。
- `ReportFieldWalker` は、型が中身を言わない項目（`object` / `JsonElement` / `JsonNode`、ジェネリックでない `IEnumerable` / `IList` / `ICollection` / `IDictionary`、`[JsonConverter]` を持つ値型でない型・プロパティ）に出会うとその場で失敗する。`Guid` は文字列と同じ扱いで数える。

新しい文字列フィールドを足したら、まずこの表と上のテストの表に区分を書く。

### 通信するもの（更新の確認）

PC ミエルが自分から外へ出す通信は、更新の確認だけです（`src/PcMieru.Update/Feed/`）。同じ LAN の中では、利用者が「つなぐ」を押した時だけ、USB で起動した PC と通信します（下の「LAN の中で通信するもの」）。計測・レポート・MCP・点検は通信しません。「Web で検索」（`ShellActions.cs`）は、利用者の既定のブラウザで検索ページを開くだけで、PC ミエル自身は送りません。

| 項目 | 中身 |
|---|---|
| いつ通信するか | 設定 `update.mode`（`%LOCALAPPDATA%\PCMieru\gui.ini`。`auto`・`notify`・`off`）が **`notify` か `auto`** のときだけ。キーが無い・読めない・知らない値は「未選択」で、`off` と同じく通信しない（`UpdateModes.MayUseNetwork`）。初回の選択の画面で利用者が選ぶ |
| 行き先 | https の `api.github.com`（`/repos/goemon0000/pc-mieru/releases/latest`）と、`github.com` の同じリポジトリの Release の添付（`/releases/download/<タグ>/…`）。リダイレクトは 1 回ずつ許可の範囲を確かめ、最大 5 回まで。https から http への切り替えは拒否（`UpdateEndpoints.cs`・`UpdateHttp.cs`） |
| 送るもの | HTTP の `User-Agent: PCMieru/<動いている版>` と `Accept` だけ。Cookie・認証情報・PC の名前・ユーザー名・ハードウェアの値・インストール先のパス・インストールの識別子は送らない（`UpdateHttp.cs` の要求を作る所）。通信の性質上、GitHub 側には通信元の IP アドレスと時刻が見える |
| 取りに行くもの | 確認では、最新の Release の情報（JSON）と、添付の manifest と `SHA256.txt`（小さな文字ファイル）。zip 本体は、`auto` の背景の確認か、`notify` の利用者が更新ボタンを押したときだけ（`StageProgress.cs`・`UpdateService.cs`）。確認の結果と zip は、manifest と `SHA256.txt` の SHA-256 で照合する |
| 頻度 | 起動の 60 秒後に最初の確認、以後は 24 時間おき。応答が無かった確認の後は 2 時間後。レート制限を受けたら 24 時間以上（最大 7 日）待つ。確認中の時刻は `%LOCALAPPDATA%\PCMieru\update\<識別子>\state.json` に残す（`UpdateSchedule.cs`・`UpdateState.cs`） |

### LAN の中で通信するもの（USB で起動した PC とつなぐ）

方式と操作の一覧は `docs/SPEC-USB-TOOLS.md` §6。

| 項目 | 中身 |
|---|---|
| いつ通信するか | 利用者がアドレス・ポート・8 桁の番号を入れて「つなぐ」を押した時から、「切断」・画面を閉じる・相手が終わる、のどれかまで。自動では始めない。LAN を探し回らない |
| 行き先 | 入れたアドレスだけ。私設アドレス（10/8・172.16/12・192.168/16・169.254/16）でなければ断る |
| 送るもの | 頼む操作の名前と、画面の言語（`ja`・`en`）だけ。この PC の計測・名前・ユーザー名・パスは送らない。8 桁の番号も送らない（知っていることの証明だけを送る） |
| 受け取るもの | 相手の PC の計測・検査の結果・出品用の文と画像・画面の画像。相手の側で識別情報を除いた物 |
| 残すもの | ドキュメントの `PCMieru\出品` に作る出品フォルダーだけ。番号・アドレスは保存せず、ログにも書かない |

### 保存するファイル一覧

PC ミエルが自分で作る、設定・状態・記録のファイルのうち、次の 9 つを挙げます。「個人情報」は、パス・ユーザー名・機器の識別子が入るかです。書いてあるのは実装を読んで確かめたことだけです。`<名前>.record.jsonl` 以外は、通常の利用で作られます。

| ファイル | 場所 | 中身 | 個人情報 |
|---|---|---|---|
| `eco-state.json` | `%LOCALAPPDATA%\PCMieru\` | 効率モードを入れる前の、プロセスの優先度クラスと電力抑制の値。キーは `<pid>:<作成時刻>`、値は優先度・制御・状態の数と「分かっているか」の真偽。動いていないプロセスは次の書き込みで消える（`EcoStateStore.cs`） | プロセス名・パス・ユーザー名は入らない |
| `<名前>.record.jsonl` | `--measure` の目印ファイルの隣（試験用。`tools/measure.ps1 -Mode record` が使う。ふつうの利用では作られない） | 計測の 1 回の実行の出来事を 1 行 1 JSON で（`begin`・`start`・`period`・`stop`・`stopped`・`gc`）。時刻・間隔・メモリの量・行数など（`MeasureRecording.cs`） | **入る**: `begin` の記録先フォルダと、`start`・`stopped` の記録ファイル（json・csv）の絶対パス。ユーザー名は、そのフォルダがユーザーのフォルダの下にあれば入る（ただし記録先は、Documents・Desktop・Downloads・PC ミエルの設定などのユーザーのフォルダの中には置けない） |
| `run-switch.json` | パーツぐらしの保存（`state.json`）と同じフォルダ。既定は `%APPDATA%\PCMieru\party\`（`RunSwitch.cs`・`PartyState.cs`） | 旧パーツぐらしのサインイン時の起動を新しい名前へ移す間の控え。段階・新しい exe の場所と起動のコマンド・旧と新の Run の値と有効の印。移し終えると消える（途中で止まった場合だけ残り、次の起動が戻すか仕上げる） | **入る**: 新しい exe の絶対パスと、旧・新の Run の値（コマンド行）。利用者のフォルダの下なら、ユーザー名が含まれる |
| `journal.json` | インストール先の `update\`（`GateFile.cs`・`TxPaths.cs`） | 更新の入れ替えが途中で止まったときの控え（形式 `pcm-journal/1`）。取引の ID・段階・やり直しの回数・旧と新の版とインストール記録の SHA-256・触るファイルの一覧（インストール先からの相対名と SHA-256）。あるあいだは「途中」の印で、起動の門が回復を案内する | 相対名と版と SHA-256 だけ。絶対パスの項目は読んだ範囲では無い |
| `blocked.json` | インストール先の `update\` | 起動しなかった版・入れ替えが成り立たなかった版を、もう一度試さないための印（形式 `pcm-blocked/1`）。`version`・`buildId`・`reason`（`launch-failed` か `generation-mismatch`）・`utc`。最大 32 件 | 入らない |
| `twins.json` | `%LOCALAPPDATA%\PCMieru\checks\baseline\`（`BaselineStore.cs`・`CheckServices.cs`） | 点検の「記憶媒体」の基準（ベースライン）が、同じ見た目のドライブを区別するための、ドライブの鍵の文字列の配列（並べ替え済み）。鍵は `v2\|sn=…\|uid=…\|model=…\|size=…\|bus=…`（場所の `loc` は双子の鍵には付かない） | **機器の識別子が入る**: ドライブのシリアル番号（`sn`）と固有 ID（`uid`）と型番。パス・ユーザー名は入らない。このフォルダの `disk-*.json` なども同じ鍵を持つ（このファイルだけの話ではない） |
| `acq-seq.json` | 同じ `…\checks\baseline\` | 点検の記録の新旧を比べるための通し番号 1 つ（`{ "seq": 数 }`）。無い・壊れているときは、記録の最大値から作り直す | 入らない |
| `RECOVER.txt` | インストール先の `update\`（`RunnerPlacement.cs`） | 回復の手順の文（日本語と英語）。入れ替えの最初の変更の前に書く。更新前後の版が入る。URL は入れない。BOM つきの UTF-8・CRLF | 入らない（版だけ） |
| `last-result.json` | インストール先の `update\`（`TxRecords.cs`） | 入れ替えまたは回復の最後の結果（形式 `pcm-last-result/1`）。`utc`・`tx`・`kind`・`outcome`・`reason`・`from`／`to`（版とビルド ID）・`detail`（ログ用の英文 1 つ） | **`detail` に入りうる**: 失敗の英文に .NET の例外メッセージがそのまま入る箇所がある（`TxEngine.Rollback.cs`・`TxEngine.Swap.cs`）。Windows の入出力エラーのメッセージにはファイルの絶対パスが入ることがあるので、人に渡す前に確かめる。それ以外の項目は版・ID・時刻だけ |

補足です。

- `journal.json`・`blocked.json`・`RECOVER.txt`・`last-result.json` は、ユーザーのフォルダではなく、**インストール先（PC ミエルを置いたフォルダ）** の `update\` に作られます。インストール先がユーザーのフォルダの下なら、そのフォルダ自体の場所にはユーザー名が入ります（ファイルの中身とは別の話です）。同じフォルダには `installed.json`・`recover.exe`・`recovery-failed`・`prev-<版>\`・`work\` も作られます（`TxPaths.cs`）。
- 更新の確認の状態は `%LOCALAPPDATA%\PCMieru\update\<識別子>\` の `state.json` と `check.lock` です（`UpdateState.cs`）。最後に見た版・Release ページの URL・断られた理由・取り込み済みの更新の場所などが入ります。識別子はインストール先の起動の門のファイルから作ります（`InstallId.cs`）。
- 共有するときは、上の「個人情報」の列が「入る」のファイルを、そのまま添付しないでください。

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
2. Content-based removal: every string goes through the regexes for user name, PC name, home folder, IP, MAC and LUID shapes. None of those regexes looks for serial-number shapes (serials are hidden by field name). A serial that was written into a model field is caught by the next two, which are not a scan of the whole report for serial-like text.
   - **Echo match** (`SerialMatcher`): before anything is hidden, the `serialNumber` / `uniqueId` values of the same report are collected; any other string field equal to, or containing, one of them has that part replaced with `<redacted>`.
   - **Shape rule**: only the four fields that hold a model name (`SerialShapedPaths`) have serial-shaped words replaced with `<redacted>`.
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
| `hardware.board.*` (manufacturer / product / BIOS / chassis / system strings, not serials) | Written by the board maker in SMBIOS / BIOS; this is the diagnosis. But product / revision / biosVersion and `hardware.memory.modules[].partNumber` have a copy of a serial of the same report replaced (the echo match; see "Serials copied into model fields"). A value that has nothing to do with a serial stays |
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
- `hardware.board.details.system.skuNumber` is kept. It says which model, not which unit. In case an OEM puts a serial in the SKU or version, the echo match and the shape rule were added (see "Serials copied into model fields" below). Whether any real OEM does this is not checked; only synthetic values were used.
- The shape rule is applied to four fields only (SKU, system version, system family, chassis version). A BIOS version, a memory part number and a board product are long letter-and-digit words by nature (`N3HET84W (1.84 )`, `M378A1K43DB2-CTD`, `21HD00FJJP`), and the rule would break them. Those three (and every other string field) get the echo match only.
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
| Model SKU (`board.details.system.skuNumber`) | **Kept**: it names the model. A copy of a serial and serial-shaped words are hidden (see "Serials copied into model fields" below) |
| Maker / model / vendor names, process image names, version resources (company / product / description / version), `signature.signer`, driver version, OS version, BIOS maker / version / date, USB VID/PID and class | **Kept**: the diagnosis itself |
| Asset tag, Windows ProductId / DigitalProductId / install id, volume serial and GUID, disk and partition GUID, GPU UUID / serial, CPU id / serial (PPIN), battery serial, USB serial and device instance id, Bluetooth address, HwProfile GUID, driver unique id, DeviceInstanceId | **Never collected** (checked in the model definitions; the collection code was read for some of these, not for all): the report models have no field for them. The reflection test fails when a string field (or a Guid, which is written as a string) is added, so adding one forces a class to be given |

### Serials copied into model fields

Some OEMs write the serial into a field that holds a model (SKU, version, family, product, BIOS version, memory part number). Hiding by field name only works for `serialNumber`, so two rules were added. Both lean to hiding too much.

**1. Echo match (every string field; JSON, Markdown and the MCP trees)**

- The `serialNumber` / `uniqueId` values of the same report are collected (plain strings and `Value<T>` wrappers). A leading `eui.` / `naa.` is dropped and the rest is compared.
- Every other string (array elements and the `source` / `detail` of a `Value<T>` included) that equals or contains one of them has just that part replaced by `<redacted>`; the surrounding text stays. Case is ignored, and a space, `-`, `_` or `.` between the characters may be present or absent.
- Floors: fewer than 6 letters and digits, fewer than 8 for digits only, and fewer than 3 distinct characters (`00000000`) are not matched, so `1`, `0` or `N/A` cannot break a good field.
- **A value with no digit is never an echo source**, even when it is what the serial field says (`Default`, `Unspecified`, `Standard`, `Notebook`, `Desktop`, `Samsung`, `Kingston`, `Microsoft`, `Generic` and so on): matching it would break fields such as `Default string` or `Samsung SSD 990 PRO`. A real serial made of letters only is therefore not hidden when it is copied (see the limits below).
- "Not filled" placeholders that do have a digit are dropped too: `SerNum0`, `16843009` (the EDID value `0x01010101`), `12345678`, `01234567`, `1234567890`, `0123456789ABCDEF` and so on, and any value containing `To Be Filled By O.E.M.`, `Default string`, `Not Specified`, `Not Provided`, `Not Defined` or `Fill By OEM`.
- Markdown has no tree, so the serials are read from the report's tree and the same match is applied to the final text. The matcher is built per call and remembers nothing from an earlier call.
- **GUI text copy** (the hardware page's Copy): when the display rows are built from the redacted tree, the static details of the screen (board product / revision / BIOS version, memory part numbers, none of which are in the tree) are put back. The same match, with the serials of the original tree, is applied to the final text after that (`HardwarePage.BuildCopyText`). The JSON copy is the tree only, so the tree match is enough.
- **MCP `get_hardware_details`**: a detail page holds only whitelisted model fields and no `serialNumber`, so a match cannot be made from the page itself. The serials are taken from the **firmware (SMBIOS) snapshot the page was made from** (types 1, 2 and 3 at 0x07, type 4 at 0x20, type 17 at 0x18). The cpu (static), memory and board pages use that snapshot anyway, so it has been read by the time the page exists. **There is no extra read and no extra wait**: the response time of the page, and what the page does when a read is slow or fails, stay as they were. The tool applies the same match to every string of the page (`deviceId` and `kind` excluded).
  - When the firmware snapshot is missing or unreadable (a failure or an exception), the page is **not passed on without the match: every text value of the page becomes `<redacted>`** (numbers and flags stay; on a cpu page the only firmware text is `socket`, so only that). It leans to hiding.
  - The serials of storage devices and displays are not an echo source for this page (the price of adding no read; see the limits). The GPU page and the live cpu page carry no firmware text, so they are not matched (the same as 0.7.8).
- A single match that takes more than 2 seconds (an abnormally long string) hides the whole string as `<redacted>`: hide, rather than let it through.
- **Whole-value match for a letters-only serial**: a serial that is made of letters only (no digit) but has 6 or more letters, 3 or more distinct ones, and is not a maker name or a "not filled" placeholder (`Samsung`, `Default`, `Desktop` and so on) is hidden when it is **the whole value of one of these five fields** (case, `-`, `_`, `.` and spaces ignored): the four of the shape rule (`skuNumber`, `system.version`, `system.family`, `chassis.version`) and the board product. It applies to the JSON and to the Markdown (the board product is printed there). When only a part is the same (`Board ZQKMXPWRTV`), or in any other field (BIOS version, part number, revision), it is not hidden: cutting a word out would break fields such as `Default string`. The rule is not applied to the GUI text copy or to the MCP detail pages.
- It does nothing when the report has no serial, when the serial is under the floors, or when the copy was written in a different spelling.

**2. Shape rule (four fields only)**

The fields are `hardware.board.details.system.skuNumber`, `system.version`, `system.family` and `chassis.version`. Each word (split at spaces, brackets, quotes, `,` `;` `:` and `=`) that meets one of the following becomes `<redacted>`. A word with `_`, `.`, `#`, `/`, `+` or any character other than letters, digits and hyphens is kept as a model.

- one hyphen-separated group of 8 or more characters with both a letter and a digit (`PF2ABCDE`, `5CD1234XYZ`, `C02XK1ABJG5H`, `SN-9X7K2M4P-0042`)
- two or more hyphens, 12 or more letters and digits in all, with a digit (`AB12-CD34-EF56`)
- digits only, 10 or more (a date such as `20240101` stays)

| Field value | Result |
|---|---|
| `PF2ABCDE` / `5CD1234XYZ` / `C02XK1ABJG5H` / `SN-9X7K2M4P-0042` | `<redacted>` |
| `Lenovo PF2ABCDE` / `SN: C02XK1ABJG5H (rev A)` / `SN=PF2ABCDE` | only the word is hidden (`Lenovo <redacted>`, `SN=<redacted>`) |
| `ThinkCentre M920q` / `Z840` / `PRIME B550-PLUS` / `Surface_Laptop_4_1950` / `8TJ88EA#ABJ` / `SF314-58` / `2.4.0` / `SKU` | kept |
| `21HD00FJJP` / `F13` / `ASUS 3801` / `N3HET84W (1.84 )` / `M378A1K43DB2-CTD` / `CT16G4DFRA32A.M16FP` in the other fields (the shape rule does not apply there) | kept (unless equal to a serial of the same report) |

Limits and guesses:

- Over-hiding: a long model such as `NP930XED-KA2US` in one of the four fields is hidden. `21HD00FJJP` would also be hidden if it were in one of the four fields (a Lenovo model normally goes in the product field, which the shape rule does not cover).
- Under-hiding: a short serial such as a 7-character service tag is not caught by shape, only by the echo match. A serial-shaped value in the BIOS version, a part number or a product that does not equal a serial of the same report stays.
- Under-hiding (serials of letters only): a serial with no digit is not an echo source, so a copy of it in another field, or in a part of a field, stays (except the whole-value match above: the whole value of one of the five fields). A letters-only serial inside a longer value stays in every output, so the outputs agree. The shape rule does not look at a word with no digit either.
- One route for all outputs (0.7.10): the whole-value match, the shape rule and the echo match all go through `SerialMatcher.ScrubField`, one entry that takes a path and a value. The outputs that use it are the report JSON (the `SimpleRedactor` tree walk), the report Markdown (the board product; not `ScrubField` itself but the same rule in two parts: `IsWholeValueAt` for the whole-value match, `Apply` for the echo cut), MCP `get_hardware_details` (each field value; the path is `<category>.<field>`), the GUI text copy (the static details put back after the tree is redacted) and PartsShare "copy the model only" (before the model text goes out). MCP `get_hardware` walks the tree itself with the `SimpleRedactor`; where its serials come from when a category is asked for is in a separate item below. The 0.7.9 limit "the whole-value match applies to the JSON and Markdown reports only" is withdrawn. No rule was added (the whole-value match of five fields, the shape rule and the echo match only). `RedactionRouteParityTests` and `HardwareCopyRouteParityTests` read one verdict per output ("hidden" / "kept" / "not shown") from the same synthetic table (`tests/Shared/RedactionCases.cs`) and compare them.
- The outputs do not all show every field: the MCP `get_hardware_details` shows the board product only (not SKU, version, family or chassis version), and the Markdown does not print the SKU and the others either. The GUI text copy puts the board product back as a static detail. So the verdicts agree for every field an output shows.
- Under-hiding (the source of `get_hardware_details`; an "exception" row of the table): the serials of storage devices and displays are not an echo source for this tool's pages (the price of adding no read; the serial sources are the SMBIOS types 1, 2, 3, 4 and 17 only). The page has no storage or display field, so only a copy of one of those two serials in a memory or board field is missed (with the same synthetic value the report hides it and the MCP page keeps it; the table lists this as an explicit exception, and a test checks that the rows with an exception note are exactly the rows where the outputs differ). The GPU page and the live cpu page carry no firmware text and are not matched.
- MCP `get_hardware` asked for one category (the 0.7.10 fix; verified): a narrowed tree holds that category only, so the serials of the other categories were not in it, and a serial copied from another category (a storage serial in the board product, a board serial in a memory part number) was not hidden. Now, when a category is asked for, the categories that have a serial (board, memory, storage, display: `SerialMatcher.HardwareSerialCategories`) other than the one asked for are read as well, and their serials are added to the echo source (`SerialMatcher.WithSerialsFrom`; the extra tree only feeds the match and is never printed). GPU, CPU, network, audio, USB, battery and OS have no serial field in the report tree, so they are not read (the GPU read also waits for the sensor host). A reflection test fails when a category with a `SerialNumber` / `UniqueId` in the model is missing from that list. With synthetic values, four shapes (a storage serial with digits inside the board product; a letters-only memory serial and a letters-only storage serial as the whole board product; a board, system or storage serial inside a memory part number) are hidden exactly as with the whole tree, through the real MCP server (the `McpGet` column of the table).
  - A failure or a late read hides everything (fail-closed, the same direction as `get_hardware_details`): if the read of any other category throws, or does not come back within 8 seconds (`McpTools.SerialReadLimit`; tests inject another value), every text value of the answer is replaced by `<redacted>` (the shape and the keys stay) and exactly one note is attached at the top level as `redactionNote` (it names the categories that could not be read; it never carries an exception message). The call itself does not fail. Swallowing the exception and going on (fail-open) would return an answer whose copies are not hidden, or leak a serial that sits in the exception message. `category=all` has every tree already and reads nothing extra.
  - How exception text is handled (unified on one rule): the text of an MCP error answer (`isError`) is the type name of the exception only (the message is dropped). It used to be `Type: message`, and a message that carries a serial (`InvalidOperationException: storage read failed STG9X7K2M4P`) came out without going through the matching against the collected serials. The two history tools follow the same rule. This holds for the failure of the asked read itself and for every other tool (`McpHardwareSerialReadTests`).
  - Cost (measured on the real machine, median of 3, first call of a process only; 0.7.9 to 0.7.10): board, memory and cpu go from about 72 to 83 ms to about 104 to 108 ms (about +25 to 35 ms: the first read of storage and displays); GPU goes from about 1150 ms to about 1206 ms; `all` reads nothing extra, so it is the same (about 1170 vs 1233 is measurement noise). The other categories are read at the same time as the asked one, so the delay is the slowest single read, not the sum (the version that ran them after the asked read took about 153 ms for board and about 1262 ms for gpu). Later calls are unchanged because the provider keeps what it read (board about 2 to 4 ms). With `--no-redact` the other categories are not read (nothing is hidden, so no source is needed; a test checks 0 extra reads).
  - What cannot be fixed (limits): a read that does not cooperate with cancellation (for example one stuck on a hung USB device) only makes the answer fail closed after the 8 second limit; the read itself may stay behind in the background because it does not honour cancellation. A limit on the whole tool call (`WaitAsync` on the tool) is not added in this change (an improvement idea). If the asked category's own read hangs, the call-wide 45 second limit is still what ends it. The CPU serial (SMBIOS type 4) has no field in the report tree, so it is an echo source only for the MCP `get_hardware_details` page. A value that comes back as a status (denied, timeout) just has no serial to add.
  - On the real machine the `board`, `memory`, `storage` and `display` sections of the narrowed calls are identical to the same sections of `all` after redaction (this PC has no serial copied across categories, so this shows the reads and the redaction are not broken on the real machine, not that nothing leaks). After the second fix, the real-machine check covers the first-call times and that no `redactionNote` appears (0 in all measured calls).
- Not verified on a real machine: this PC has no letters-only serial (judged from synthetic values and the code). The failure and late-read paths were checked only with synthetic values and substituted reads (no read was made to fail on the real machine, and no stuck USB device was attached).
- The CPU serial (SMBIOS type 4) is an echo source only for the MCP `get_hardware_details` page; the report and GUI trees have no CPU serial field.
- The build-code outputs (`pcmi parts --code`, the GUI BuildCodeDialog, and the board Product and memory PartNumber that `WindowsBuildReaders` reads) do not go through this matching: the model text in the code is what that path read. They are not in the scope of this hiding.
- PartsShare (verified; reproduced with synthetic values): modules of the same model are merged before the hiding, so two memory modules whose part numbers differ only by the serial copied into them stay two rows and, after the cut, are two identical `PN-<redacted>` rows (each with count 1). A CPU whose name and vendor are both hidden keeps a row with the CPUID only (a made-up case: the name equal to the serial). Neither leaks anything; both are looks only and not fixed.
- Over-hiding (one example each): an 8-digit serial also hides a `biosDate` with the same digits (`2025-10-01` and `20251001`); a serial that equals the head of a model (serial `X670E1234`, model `X670E1234 PRO`) hides that part of the model.
- PartsShare "copy the model only" is covered since 0.7.10 (it was outside before). Each model text goes through `ScrubField` before it leaves; a text that is hidden whole is left out (null), a text with only a serial cut from it keeps `<redacted>` in its place. The serials are collected from the same hardware tree.
- Under-hiding (spellings changed on purpose): full-width letters and digits, zero-width characters inside the serial, `.` `_` `/` inside a word in the shape rule's fields (`PF2.ABCDE`, `PF2_ABCDE`, `PF2/ABCDE`: the shape rule keeps a word with `_` `.` `/` as a model), and hyphen runs under 8 characters per group (`PF2A-BCDE-F`: two hyphens but under 12 characters) are not hidden. The echo match allows one space, `-`, `_` or `.` between characters, not full-width, zero-width or doubled separators. These are not fixed: going further would start to break model names, on a guess.
- The thresholds (8, 10, 12) are guesses fitted to this PC and to synthetic values; how real OEMs write SKU / version was not researched (no web check).
- Neither rule scans the whole report for serial-like text. The shape rule looks at four fields; the echo match looks only for the serial values of the same report.
- With `redact:false` nothing changes (neither rule runs when the redactor is disabled).

**There is no content rule for GUID shapes.** Many GUID-shaped values are what a diagnosis needs: the check history's `runId` (the key `get_check_history` takes back), a partition's type GUID (Basic data and so on), a device class GUID. Hiding them would make a history entry impossible to look up or break the reading of partitions. The Windows* diagnostic tools compare the output before and after redaction and turn changed fields into "not collected / redacted", so masking every GUID would silently change those too. The one GUID that is unique to a machine, the NIC id, is therefore hidden **by its path**. MAC-shaped text (`xx:xx:xx:xx:xx:xx`) is still caught by the content pass as before.

`get_hardware_details` is a separate route with a key whitelist and HMAC device ids, and it uses HMAC device ids instead of device instance ids. The echo match is applied to its pages, as described above.

### Not covered

- The Windows* diagnostic MCP tools: they have their own always-on redaction and field catalog.
- CLI services / startup (`ServiceInfo` / `StartupItem` / `SessionInfo`): not in the report and not through the Redactor.
- The report models contain no printer name, share name, window title or scheduled-task name.
- `pcmi proc` and `pcmi perf`: they only print locally and do not go through the Redactor (the MCP `get_process` does).

### What keeps this true (tests)

- `ReportRedactionClassificationTests`: counts every string field by reflection and fails if one is missing from this table (or if the table keeps a stale entry).
- `ReportRedactionMarkerTests`: puts a marker in every person-nameable field and in every machine-unique identifier (serials, MAC, LUID, NIC GUID, EDID serial), built through the real converters, and checks no marker comes out of the JSON, Markdown and MCP paths (`get_report` / `get_hardware` / `get_system_summary` through the real server). It also checks that maker, model, driver version, VID/PID, image name, signer, a partition type GUID and a `runId` are not hidden.
- `SerialLookalikeTests`: the echo match (case, separators, short values, placeholders, values with no digit, maker names, `uniqueId`, arrays, no memory between calls, `redact:false`, a timeout hides the whole string), the shape-rule table (serial shapes hidden, including the `SN=` form; models, versions and part numbers kept), and that the shape rule covers only the four fields.
- `HardwareCopyEchoTests` (Gui.Tests): a serial copied into a static detail that the GUI text copy puts back (product / revision / biosVersion / partNumber) does not come out; an unrelated value stays; `redact:false` changes nothing.
- `McpHardwareDetailsEchoTests`: through the real `HardwareDetailReader` and the real MCP server, with a different serial in each SMBIOS structure (types 1, 2, 3, 4 and 17), a copy of each one (board biosVersion / product / revision, cpu socket, a memory part number) does not appear in `get_hardware_details` (drop one source and exactly that row goes red); other fields and another module's part number stay. A hardware provider that is slow (12 s, an uncancellable `Sleep`), throws or throws asynchronously leaves the page in the same shape and under 5 s (reading anything beside the page goes red). When the serials cannot be made or the firmware read fails, every text value becomes `<redacted>`.
- `RedactionRouteParityTests` (Cli.Tests) and `HardwareCopyRouteParityTests` (Gui.Tests): from one synthetic table (`tests/Shared/RedactionCases.cs`: a serial with digits as the whole value or inside one, a letters-only serial as the whole value or inside one, a maker name, `Default string`, under 6 characters, a model name, and each of the SKU / version / family / chassis version fields and the memory part number) they check that the report JSON and Markdown, MCP `get_hardware_details`, MCP `get_hardware` asked for the one category of the field (no exception is allowed: it must give the report JSON's verdict; putting the serial source back to the narrowed tree turns it red) and the GUI text copy agree on "hidden / kept / not shown" (read as the difference from a machine with a neutral value, so the serial field itself does not enter the verdict). The known limit that storage and display serials are not an echo source of `get_hardware_details` is an explicit exception row, and a test checks that the rows with an exception note are exactly those where the outputs differ. Breaking the shared entry `ScrubField` turns them red. The exact redacted text of the four shape-rule fields (`Rev XZQ7KMXPWRTVX b` becomes `Rev <redacted> b`) is also checked, so swapping the shape rule and the echo cut turns it red.
- `McpHardwareSerialReadTests` (Cli.Tests): the real MCP server with a read whose count and failure can be substituted. For the asked category (board, memory, cpu, gpu) crossed with the failing category (storage with an `InvalidOperationException`, display with a `Win32Exception`; both messages carry the serial) the answer must show neither the serial nor the message, every text value must be `<redacted>`, and exactly one `redactionNote` must be present. The same holds for a read that never comes back (limit 0, and a `TaskCompletionSource` released by hand; no timed wait). Also: the other reads start together with the asked one; with `--no-redact` no other category is read; normally each other category is read once; `all` reads nothing extra; error text is the type name only. Swallowing the exception and going on, dropping the note, running the reads in series, reading under `--no-redact`, removing the limit, and putting the message back in the error text each turn it red.
- `SerialLookalikeTests` also checks that a matcher with only letters-only serials is not empty and that `ScrubField` answers the same as the `SimpleRedactor` walk; `PartsShareHardeningTests` that no serial is in the copy-the-model-only export and that a model name is (and pins, as known limits, that two memory modules differing only by the serial in the part number give two identical rows, and that a CPU with name and vendor hidden keeps a CPUID-only row).
- `SerialLookalikeTests` has a whole-value table for letters-only serials (the five fields, lower case, separators, the wrapped form, a part only, other fields, maker names, short values, `redact:false`) and `ReportRedactionMarkerTests` the board product whole-value case (JSON and Markdown).
- `ReportRedactionMarkerTests` also puts serial-shaped markers in SKU / version / family / chassis version and copies a serial into kept fields, and checks nothing comes out of the JSON, Markdown, MCP tree and real MCP paths. With a rule disabled these go red. A model-like SKU (`Z840 Workstation`) must stay in the JSON (the Markdown does not print the SKU).
- `ReportFieldWalker` fails on a field whose type does not say what it holds (`object` / `JsonElement` / `JsonNode`, a non-generic `IEnumerable` / `IList` / `ICollection` / `IDictionary`, a class or property with its own `[JsonConverter]` that is not a value type). A `Guid` is counted like a string.

When you add a string field, first give it a class here and in the test's table.

### What the app sends (the update check)

The only traffic PC Mieru starts by itself is the update check (`src/PcMieru.Update/Feed/`). Measuring, the report, MCP and the checks send nothing. "Search the web" (`ShellActions.cs`) only opens a search page in the person's default browser; PC Mieru sends nothing itself.

| Item | What it is |
|---|---|
| When | Only when the setting `update.mode` (`%LOCALAPPDATA%\PCMieru\gui.ini`; `auto`, `notify`, `off`) is **`notify` or `auto`**. A missing, unreadable or unknown value is "not chosen yet" and, like `off`, does not use the network (`UpdateModes.MayUseNetwork`). The person chooses in the first-run choice screen. |
| Where | `api.github.com` over https (`/repos/goemon0000/pc-mieru/releases/latest`) and the release assets of the same repository on `github.com` (`/releases/download/<tag>/...`). Each redirect is checked against the allowed hosts, at most 5, and https to http is refused (`UpdateEndpoints.cs`, `UpdateHttp.cs`). |
| What is sent | The HTTP headers `User-Agent: PCMieru/<running version>` and `Accept`, and nothing else: no cookie, no credential, no PC name, user name, hardware value, install path or install id (the request builder in `UpdateHttp.cs`). By the nature of the connection, GitHub sees the IP address and the time. |
| What is fetched | A check reads the latest-release JSON and the attached `manifest.json` and `SHA256.txt` (small text files). The zip itself is downloaded only by the background check in `auto`, or when the person presses the update button in `notify` (`StageProgress.cs`, `UpdateService.cs`). What is fetched is checked against the SHA-256 in the manifest and in `SHA256.txt`. |
| How often | The first check 60 seconds after the app starts, then every 24 hours. After a check that got no answer, 2 hours. After a rate limit, 24 hours or more (7 days at most). The times are kept in `%LOCALAPPDATA%\PCMieru\update\<id>\state.json` (`UpdateSchedule.cs`, `UpdateState.cs`). |

### The files the app keeps

These are nine of the settings, state and record files the app writes itself. "Personal information" means paths, user names and machine identifiers. Everything here was read from the implementation. All but `<name>.record.jsonl` are written in ordinary use.

| File | Where | What it holds | Personal information |
|---|---|---|---|
| `eco-state.json` | `%LOCALAPPDATA%\PCMieru\` | The priority class and power throttling a process had before efficiency mode was applied. The key is `<pid>:<creation time>`; the value is the priority, control and state numbers and a "known" flag. Entries for processes that are gone are removed on the next write (`EcoStateStore.cs`). | No process name, path or user name. |
| `<name>.record.jsonl` | Next to the `--measure` marker file (test only; used by `tools/measure.ps1 -Mode record`; not written in ordinary use) | The events of one measured run, one JSON per line (`begin`, `start`, `period`, `stop`, `stopped`, `gc`): times, intervals, memory sizes, row counts (`MeasureRecording.cs`). | **Yes**: the recording folder in `begin` and the absolute paths of the recording files (json, csv) in `start` and `stopped`. The user name is in them when the folder is under a user folder (the recording folder cannot be inside Documents, Desktop, Downloads or the PC Mieru settings folders). |
| `run-switch.json` | The same folder as the Parts Life save (`state.json`); by default `%APPDATA%\PCMieru\party\` (`RunSwitch.cs`, `PartyState.cs`) | A note kept while the old Parts Life sign-in start entry is moved to the new name: the phase, the new exe and its start command, the old and new Run values and the enabled marks. Deleted when the move is done (it stays only if the move was interrupted; the next start undoes or finishes it). | **Yes**: the absolute path of the new exe and the old and new Run values (command lines). Under a user folder they contain the user name. |
| `journal.json` | `update\` in the install folder (`GateFile.cs`, `TxPaths.cs`) | The note of an update swap that stopped halfway (format `pcm-journal/1`): the transaction id, the phase, retry counts, the old and new versions and install records with SHA-256, and the files it touches (names relative to the install folder, with SHA-256). While it exists the launch gate treats the install as "in the middle" and points to recovery. | Relative names, versions and SHA-256 only. I found no absolute-path field in what I read. |
| `blocked.json` | `update\` in the install folder | Marks of versions that did not launch or whose swap did not hold, so they are not tried again (format `pcm-blocked/1`): `version`, `buildId`, `reason` (`launch-failed` or `generation-mismatch`), `utc`. At most 32 entries. | No. |
| `twins.json` | `%LOCALAPPDATA%\PCMieru\checks\baseline\` (`BaselineStore.cs`, `CheckServices.cs`) | A sorted array of drive key strings the storage check's baseline uses to tell identical-looking drives apart. A key is `v2\|sn=...\|uid=...\|model=...\|size=...\|bus=...` (`loc` is not part of a twin key). | **Machine identifiers**: the drive serial number (`sn`), the unique id (`uid`) and the model. No path or user name. The other files in this folder (`disk-*.json` and so on) carry the same keys; it is not only this file. |
| `acq-seq.json` | The same `...\checks\baseline\` | One counter that orders the check records, `{ "seq": N }`. If it is missing or damaged it is rebuilt from the largest value among the records. | No. |
| `RECOVER.txt` | `update\` in the install folder (`RunnerPlacement.cs`) | A recovery guide (Japanese and English), written before the swap's first change. It names the versions before and after. No URL. UTF-8 with BOM, CRLF. | No (versions only). |
| `last-result.json` | `update\` in the install folder (`TxRecords.cs`) | The last result of a swap or a recovery (format `pcm-last-result/1`): `utc`, `tx`, `kind`, `outcome`, `reason`, `from` / `to` (version and build id) and `detail` (one English sentence for the log). | **`detail` can**: in some failure paths it carries the .NET exception message as is (`TxEngine.Rollback.cs`, `TxEngine.Swap.cs`), and a Windows I/O error message can contain an absolute file path. Check it before passing it on. The other fields are versions, ids and times. |

Notes.

- `journal.json`, `blocked.json`, `RECOVER.txt` and `last-result.json` are written to `update\` in the **install folder (where PC Mieru was put)**, not to a user folder. If the install folder is under a user profile, the location of the folder itself contains the user name (separate from the file contents). The same folder also gets `installed.json`, `recover.exe`, `recovery-failed`, `prev-<version>\` and `work\` (`TxPaths.cs`).
- The update check keeps its state in `state.json` and `check.lock` under `%LOCALAPPDATA%\PCMieru\update\<id>\` (`UpdateState.cs`): the last version seen, the Release page URL, why a release was refused, where a staged update is, and so on. The id is made from the launch gate file in the install folder (`InstallId.cs`).
- When sharing, do not attach, as they are, the files marked "Yes" in the last column above.

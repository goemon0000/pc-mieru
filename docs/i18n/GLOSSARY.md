# 用語集 / Glossary

日本語を先に、英語を後に書きます。 / Japanese first, English after.

翻訳の AI が、訳さない語と、訳す語の揺れを防ぐための表です。表の「ja」は現在の日本語表（`ja`）で実際に使われている訳で、
各言語の訳でも、その言語で同じ役割の語を 1 つに決めて、画面ごとに揺らさないでください。使い方は [INSTRUCTIONS.md](INSTRUCTIONS.md)、複数形は [PLURALS.md](PLURALS.md)。

## 1. 訳さない語

そのまま書きます（大文字小文字も変えない）。文の中では、その言語の文法に合わせて前後の助詞や冠詞だけを変えます。

### 製品名

| 英語表の綴り | 扱い |
|---|---|
| PC Mieru | 製品名。日本語では「PCミエル」（`core.app.name`）。ラテン文字を使う言語では `PC Mieru` のまま。ロシア語・韓国語・中国語でも音訳せず `PC Mieru` と書く |
| Parts Life | 付属アプリの名前。日本語では「パーツぐらし」。ほかの言語では `Parts Life` のまま訳さない |
| PartsLife / PartsParty | 内部で使う古い名前（ファイル名・設定の語）。そのまま |
| pcmi | コマンドラインの実行ファイル名。そのまま |
| Windows、Microsoft、GitHub、NVIDIA、AMD、Intel | 他社の製品名・社名。そのまま |
| DisplayPort、HDMI、USB、Bluetooth、Wi-Fi、Thunderbolt | 規格の名前。そのまま |

オーナー確認待ち: 製品名の扱い（`PC Mieru` を音訳しないこと、`Parts Life` を日本語以外で原語のままにすること）は作者の案で、オーナーの確認がまだです。確認が取れるまでこの表のとおりに訳し、変わったらこの表を直します。

### 略語・専門用語

次の語は、日本語表でもそのまま書かれています。どの言語でも訳さず、略語を展開もしません。

| 語 | 補足 |
|---|---|
| MCP | Model Context Protocol。AI ソフトとの接続の仕組みの名前 |
| SMBIOS | 部品情報の規格の名前 |
| WHEA | Windows のハードウェアエラーの仕組みの名前（イベントログの提供元名でもある） |
| GPU、CPU、RAM、VRAM | 画面の見出しでは、各言語で一般的な表記があればそれに従ってよいが、略語が通じるなら略語のまま |
| BIOS、UEFI、TPM、Secure Boot | `Secure Boot` は日本語では「セキュアブート」（`cli.field.secureBoot`）のように各言語の通例の表記を使ってよい。迷ったら原語 |
| NVMe、SATA、ATA、PCI、PCIe、SMART、HDCP | 規格名 |
| PID、ZIP、JSON、CSV、SHA256、SSID、MAC、IP、DNS | 技術用語 |
| UAC | Windows の管理者の確認の画面の名前。英語表の多くの文は「administrator approval」と書き UAC とは書かないが、`gui.admin.hint.net` と `gui.settings.admin.always.tip` は「(UAC)」と書いている。英語表に「UAC」と書いてある文では、その位置に `UAC` をそのまま残す（訳さない・展開しない）。書いていない文には `UAC` を足さず、各言語の Windows が使う「管理者の確認」にあたる語を使う |
| Helper | 管理者の権限で動く補助プログラム。文中では `PCMieru.Helper.exe` を指すときだけ原語。一般名詞として使う箇所は訳してよい |

### 書き換えてはいけないもの

- イベントログの提供元名: `disk`、`ntfs`、`stornvme`、`volmgr`、`WHEA`、`Kernel-Power`（イベント ID の `41` も）。日本語表も「disk のエラー（7 日）」のように原語のまま。
- ファイル名・フォルダ名: `PCMieru.Helper.exe`、`PCMieru.NetMeter.exe`、`PCMieru.Party.exe`、`SHA256.txt`、`PCMieru.gate.txt`、`*.json`、`*.txt`。
- コマンドの形・オプション名: `pcmi <command> [options]`、`--elevate`、`--dry-run`、`--yes`、`--started-at`、`--share`、`--code`、`--details`、`--json`、`--sample`、`--lang ja|en`、`--no-redact`、`-h/--help`、`--version`。`<command>` `[options]` の山括弧・角括弧も。
- Windows の性能カウンターなどの名前: `_PKG` など（英語の値のまま）。
- 見出しの印: `[Possible]`、`[Fact]`（事実と推測を分ける印。括弧ごとそのまま）。
- 数値の書式: `{value}`、`{count}`、`{n}`、`{0}` などの `{...}` の中。詳しくは INSTRUCTIONS.md。
- 単位の記号は各言語の通例に従う（INSTRUCTIONS.md の「単位」）。ただし `MiB/s`、`MHz`、`GB` のようなデータの単位は変えない。

## 2. 決めた訳語

左の英語は英語表で使われている語、右の日本語は日本語表の訳です。各言語では、その言語で同じ役割の語を 1 つに決め、画面・CLI・レポートのどこでも同じ語を使ってください。

| 英語 | 日本語 | 注意 |
|---|---|---|
| Overview | 概要 | 左のメニューの名前 |
| Performance | パフォーマンス | 同上 |
| Processes | プロセス | 「プロセス数」（Processes の列）も同じ語 |
| Services | サービス | Windows のサービス |
| Checks | 点検 | メニュー名。部品の状態を調べる機能。動詞の「check」とは区別する |
| Report | 診断レポート | 診断レポートの画面と出力 |
| Recording | テストの記録 | 計測の記録（機能名）。動詞の「記録中」は Recording（状態） |
| Recordings | テストの記録の一覧 | |
| History | 履歴 | 点検の履歴 |
| Settings | 設定 | |
| Language | 表示言語 | UI の言語。文章の言語ではない |
| Theme | テーマ | |
| Hardware | 部品 | レポートの「部品」の節。部品の種類（Memory など）の見出しとは別 |
| Memory | メモリ | RAM。ストレージと混同させない |
| Storage | ストレージ / 記憶媒体 | 日本語表には 2 つの語があるが、各言語では 1 つに揃える |
| Disk | ディスク | 使用率・応答時間の対象 |
| Network | ネットワーク | |
| Display | ディスプレイ | |
| Audio | オーディオ | |
| Battery | バッテリー | |
| Fan | ファン | |
| Power | 消費電力 | 電力の値（W）。電源 on/off の意味ではない |
| Temperature | 温度 | |
| Health | 健康 | ストレージの健康状態。医療ではなく、劣化の度合い |
| Priority | 優先度 | プロセスの優先度 |
| Logical processors | 論理プロセッサ数 | |
| Terminate / End process | 終了する | プロセスを終わらせる。「kill」と強く書かず「終了」に揃える |
| Copy | コピー | |
| Cancel | キャンセル / 中止 | 日本語表は、閉じる操作は「キャンセル」、処理を止める操作は「中止」。分けられる言語では分ける |
| Close | 閉じる | |
| Save | 保存 | |
| Yes / No | はい / いいえ | |
| OK | OK | 日本語表の「取得済み」は値の状態（`core.status.ok`）の訳で、ボタンの OK とは別 |
| administrator approval | 管理者の許可 / 確認 | UAC の確認画面。「管理者の許可を求めています」のように、Windows が表示する確認を指す |
| Run as administrator | 管理者として実行する | |
| sensor driver | 温度を読むドライバ | 温度センサーを読むためのドライバ。ない場合の説明に出る |
| Sustained | 持続値 | 負荷が続いた終盤の中央値（レポートの用語）。「持続」は 1 語に揃える |
| median | 中央値 | |
| the recording | 記録 | 「テストの記録」の略。1 つの記録を指すときの語 |

## 3. 迷ったとき

- 日本語表（`ja`）と英語表（`en`）の両方を見て、どちらにも出てくる意味を取ります。日本語表は英語の直訳ではなく、画面に合わせて言い換えている箇所があります。
- 新しい訳語を決めたら、この表に足して、同じ語を全言語で使ってください（足すときは、表の「注意」に使う場面を 1 行書きます）。
- 文の長さやトーンは INSTRUCTIONS.md に従います。この表は語のためのものです。

---

# Glossary (English)

This sheet keeps the AI translator from translating words that must stay as they are, and from drifting between two translations of the same word. The Japanese column is what the shipping `ja` table uses today. In every language pick one word for each row and use it on every screen. How to translate: [INSTRUCTIONS.md](INSTRUCTIONS.md). Plural forms: [PLURALS.md](PLURALS.md).

## 1. Do not translate

Write these exactly as they are (same case). Inside a sentence only the surrounding grammar changes (particles, articles).

### Product names

- PC Mieru: the product. In Japanese it is "PCミエル" (`core.app.name`). Languages that use Latin script keep `PC Mieru`. Russian, Korean and Chinese also keep `PC Mieru` and do not transliterate it.
- Parts Life: the companion app. Japanese calls it "パーツぐらし". Every other language keeps `Parts Life` untranslated.
- PartsLife, PartsParty: old internal names (file and setting names). Unchanged.
- pcmi: the command-line executable. Unchanged.
- Windows, Microsoft, GitHub, NVIDIA, AMD, Intel, DisplayPort, HDMI, USB, Bluetooth, Wi-Fi, Thunderbolt: other companies' and standards' names. Unchanged.

Awaiting the owner's confirmation: how the product names are handled (`PC Mieru` is not transliterated, `Parts Life` stays in the original outside Japanese) is the author's proposal and the owner has not confirmed it yet. Translate as this sheet says until then; if it changes, this sheet changes.

### Acronyms and technical terms

MCP (Model Context Protocol), SMBIOS, WHEA, GPU, CPU, RAM, VRAM, BIOS, UEFI, TPM, NVMe, SATA, ATA, PCI, PCIe, SMART, HDCP, PID, ZIP, JSON, CSV, SHA256, SSID, MAC, IP, DNS stay as written, and are not expanded. The Japanese table writes them as they are. Where a language has a common established form for a heading (for example "Secure Boot"), it may use that; when in doubt keep the original.

### Never edit

- Event-log provider names: `disk`, `ntfs`, `stornvme`, `volmgr`, `WHEA`, `Kernel-Power` (and the event ID `41`). The Japanese table also keeps them in English: "disk のエラー（7 日）".
- File and folder names: `PCMieru.Helper.exe`, `PCMieru.NetMeter.exe`, `PCMieru.Party.exe`, `SHA256.txt`, `PCMieru.gate.txt`, `*.json`, `*.txt`.
- Command syntax and option names: `pcmi <command> [options]`, `--elevate`, `--dry-run`, `--yes`, `--started-at`, `--share`, `--code`, `--details`, `--json`, `--sample`, `--lang ja|en`, `--no-redact`, `-h/--help`, `--version`, including the angle and square brackets.
- Windows performance counter names such as `_PKG`.
- The markers `[Possible]` and `[Fact]` (they separate facts from guesses), brackets included.
- Everything inside `{...}`: `{value}`, `{count}`, `{n}`, `{0}`. See INSTRUCTIONS.md.
- Data units (`MiB/s`, `MHz`, `GB`) are not converted; the symbols for time and temperature follow the language's convention (INSTRUCTIONS.md, "Units").

## 2. Fixed vocabulary

The table in section 2 above is the same list: the English word is the one the English table uses, the Japanese word is the `ja` translation. Notes in English for the less obvious rows:

- Checks = the menu entry and feature that inspects the state of a part (点検). Do not confuse with the verb "check".
- Recording = a test recording of sensor values (テストの記録), also the state "Recording" (記録中).
- Hardware = the report section (部品); Memory/Storage/Display... are the part categories inside it.
- Storage: the Japanese table has two words (ストレージ and 記憶媒体). Pick one word per language.
- Power = power draw in watts, not "power on/off".
- Health = how worn a storage device is, not a medical word.
- Terminate / End process: use "end", not a forceful word like "kill".
- Cancel / Close / Stop: the Japanese table separates "dismiss a dialog" (キャンセル) from "stop a running job" (中止); keep that split where the language has two words.
- OK as a button stays OK. `core.status.ok` is a status ("obtained"), not a button.
- administrator approval = the Windows confirmation (UAC) screen; do not invent a new term. UAC itself: where the English text writes "(UAC)" (`gui.admin.hint.net`, `gui.settings.admin.always.tip`) keep `UAC` as it is, neither translated nor expanded; where the English does not write it, do not add it.
- Sustained = the median of the readings near the end of the load (持続値); one word throughout.

## 3. When in doubt

Read both the `ja` and the `en` table: the Japanese is not a literal translation and sometimes rephrases for the screen. When you settle a new term, add it here with a one-line note on where it appears, and use it in every language.

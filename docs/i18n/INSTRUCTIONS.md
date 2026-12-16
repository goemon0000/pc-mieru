# 翻訳者（AI）への指示（日本語）

**この手引きで作った訳は AI の訳で、誤りを含むことがあります。母語の話者による確認はしていません。** 訳は埋め込まれていますが、有効にするのは 0.9.0（未公開）の最後の作業です（`docs/review/RELEASE-0.9.0-CHECKLIST.md`）。

PCミエルの画面・コマンド・レポートの文を、ドイツ語・スペイン語・フランス語・韓国語・ポルトガル語（ブラジル）・ロシア語・中国語（簡体字・繁体字）へ訳すときの決まりです。
英語は後半（English）に同じ内容があります。語の扱いは [GLOSSARY.md](GLOSSARY.md)、複数形の形は [PLURALS.md](PLURALS.md) を見てください。

## 1. 作業の流れ

```
dotnet run --project tools/i18n-export -- export <tag> [--todo] --out todo.json   # 訳す文を JSON で受け取る
（翻訳）                                                                   # 下の「返す形」で返す
dotnet run --project tools/i18n-export -- import <tag> translated.json             # i18n/<tag>.json へ書く
dotnet run --project tools/i18n-export -- validate <tag> --strict --complete       # 検査（0 で終わるまで直す）
```

`<tag>` は `de` `es` `fr` `ko` `pt-BR` `ru` `zh-Hans` `zh-Hant`。`ja` と `en` は C# の中に書いてあるので訳しません。

- export の各項目: `key`（変えない）、`en`（英語）、`ja`（日本語）、`placeholders`（この文に要る `{...}` の名前）、`plural`（複数形か）、`categories`（その言語の形）、`status`（`missing` 未訳 / `translated` 済み / `stale` 英語が変わった / `invalid` 検査に落ちる / `damaged` 壊れた項目）、`existing`（今の訳）。
- `status` が `stale` や `invalid` のものは、今の英語（`en`）と日本語（`ja`）を読み直して訳し直します。`existing` は参考で、そのまま写しません。
- `src`（英語の指紋）は取り込み時にツールが今の英語から作り直します。訳す側は書かなくてよく、書いても記録には使われません（英語が export 時から変わっていれば `english-changed` の警告が出ます）。

### 返す形

次のどちらでも読めます。`key` と `t` だけで足ります。

```json
[
  { "key": "gui.nav.overview", "t": "Übersicht" },
  { "key": "cli.kill.multiple", "t": "{count} Prozesse passen zu „{name}“. Es wurde nichts beendet. ..." }
]
```

```json
{ "entries": { "gui.nav.overview": "Übersicht" } }
```

- `key` は export のものをそのまま。キーを作ったり書き換えたりしません。
- 訳せない・訳さない文（`en` のままでよい名前や記号だけの文）も、省かず `t` に同じ文を書きます。
- 1 つでも検査に落ちると、`--partial` が無い限り何も書かれません。`validate` のメッセージの `[コード]` を見て直してください。

## 2. 変えてはいけないもの

1. **`{...}` はそのまま**: `{name}` `{count}` `{n}` `{value}` `{0}` `{1}` など、波括弧とその中の綴りを 1 字も変えません。**足さない・落とさない・名前を訳さない**（`{count}` を `{件数}` や `{ count }` にしない）。語順は自由に変えてよく、`{0}` と `{1}` の順番が入れ替わってもかまいません。英語表に無い `{...}` を足すと検査（`placeholders`）で落ちます。
2. **構文・名前**: `pcmi <command> [options]`、`--elevate` `--dry-run` `--yes` などのオプション名、ファイル名（`PCMieru.Helper.exe` `SHA256.txt` ...）、イベントログの提供元名（`disk` `ntfs` `stornvme` `volmgr` `WHEA` `Kernel-Power`）、`[Possible]` `[Fact]`、`_PKG`。詳しくは GLOSSARY.md の「書き換えてはいけないもの」。
3. **`|` と改行の数**: ファイル選択の絞り込み（`JSON (*.json)|*.json|All files (*.*)|*.*`）は `|` で区切った組です。`|` を増やしたり減らしたりしません（表示名だけ訳し、`*.json` の側は変えません）。絞り込みの `*.json` のような部分（奇数番目の片）は 1 字も変えられません。`|` の数が英語と合わないと `structure` のエラーで取り込めません。`\n` で 2 行にした文は 2 行のままにします（改行の数が違うと `structure` の警告）。波括弧は `{name}` の形に対になっている必要があり、`{count} Elemente {` のように片側だけ残ると `structure` のエラーです。
   タブ・復帰（CR）・DEL（U+007F）・C1 制御文字（U+0080〜009F）などの制御文字と、見えない記号（U+061C、U+180E、ゼロ幅スペース U+200B、U+200E/200F、U+2028/2029、U+202A〜202E、U+2060〜2064、U+2066〜2069、U+206A〜206F、U+FEFF、U+FFF9〜FFFB）、何も描かない埋め文字（ハングルのフィラー U+115F、U+1160、U+3164、U+FFA0）、タグ文字（U+E0000〜E007F）、対になっていないサロゲート（U+D800〜DFFF）は、英語に無ければ `control` のエラーです。改行は `\n` だけを使います（U+2028/2029 は改行にしない）。ゼロ幅結合子（U+200D）・ゼロ幅非結合子（U+200C）・異体字セレクタ（U+FE00〜FE0F）・改行なしスペース（U+00A0）・全角スペース（U+3000）・ソフトハイフン（U+00AD）は、その言語の綴りや絵文字に要ることがあるので使えます。絵文字（サロゲートペア）は 1 文字として扱い、そのまま使えます。
   **限界（検査を通さないと守られません）**: 手で直した翻訳ファイルに見えない文字が入っていても、アプリはそのまま表示します（実行時に文字を検査はしません）。`control` を止められるのは `validate`・`import` だけなので、ファイルを手で編集したら必ず `validate` を実行してから渡してください。
   コマンドラインのヘルプにある「オプションとその値の並び」（例: `--lang ja|en`）は訳さず、そのまま残します。`--lang de|fr` のように値を変えると、そのとおりに打っても受け付けられないので `literal` のエラーです。
4. **製品名・略語**: `PC Mieru`、`Parts Life`、MCP、SMBIOS、WHEA、GPU、VRAM など。GLOSSARY.md の 1 を見てください。

## 3. 複数形（CLDR）

複数形は CLDR の分類（`one` `few` `many` `other`）で書きます。**どの形が要るかは言語で決まっていて**、PLURALS.md の表（`pluralCategories`）のとおりです。

| 言語 | 書く形 |
|---|---|
| de | `one` `other` |
| es・fr・pt-BR | `one` `other`（`many` は任意） |
| ru | `one` `few` `many` `other` |
| zh-Hans・zh-Hant・ko | `other` だけ |

- `plural: true` の項目のキーは `key#one` `key#few` `key#many` `key#other` の形です。`categories` に出ている形を、それぞれ別の項目として 1 つずつ訳します。**`#other` は必ず書きます**（書かない形は `#other` に落ちます）。
- 数は `{count}` で入ります。**`{count}` を落としてよいのは「ちょうど 1 を意味する形」だけ**で、de と es の `#one` です（「1 つのファイル」と書ける）。fr・pt-BR の one は 0 を含み、ru の one は 21・101 を含むので、`{count}` を残します。ru の few・many、de の other など、ほかのすべての形も残します（残さないと `count` のエラー）。
- ロシア語: 1・21・101 は `#one`、2〜4・22〜24 は `#few`、0・5〜20・25〜30 は `#many`、小数は `#other`。例（`{count}` ファイル）: 1 → `#one`、2 → `#few`、5 → `#many`、22 → `#few`。
  ```
  files#one   {count} файл
  files#few   {count} файла
  files#many  {count} файлов
  files#other {count} файла
  ```
- 0.8.0 の英語表には `#` つきのキーが無く、`{count}` を使う文（31 本）はすべて**素のキー**です。素のキーは数で形が変わらないので、**どの数でも成り立つ書き方**にします（ロシア語なら「Совпадающих процессов: {count}」のように数を後ろに置く書き方）。素のキーの `{count}` は、どの言語でも落とせません。

## 4. 単位・数・ハードウェア用語

- **その言語の通例に従う**。日本語表の「3 分」「5 秒」のように、時間は `s` `min` `h` `d` を、その言語で普通の表記にします（de: `Min.` `Std.` `Tg.`、ru: `мин` `ч` `с` `дн.`、zh: `分钟` `小时` `秒`、ko: `분` `시간` `초` ...）。その言語の Windows が画面に出す書き方が基準です。
- 温度は `°C`（`{value} °C`）。日本語表は `℃` を使う箇所があるが、他言語は `°C` でよく、数との間隔もその言語の通例に従います。
- `MHz` `MiB/s` `MB/s` `GB` `W` などのデータ・電力の単位は変えません。換算もしません（数は `{...}` が入れます）。
- 文に直接書かれた数（`0.5 s`、`2 min`、`78 °C`、`83 °C`、`200 MB`）は、その言語の小数点（`0,5 s` など）で書きます。数そのものは変えません（上限温度の数を変えると意味が変わります）。
- `core.fmt.dateTime` は日付・時刻の **.NET 書式**です（`yyyy` `MM` `dd` `HH` `mm` `ss` の文字は訳さない・単語に直さない）。変えてよいのは、並べる順と区切りだけです（de: `dd.MM.yyyy HH:mm:ss`）。書式として不正な値は読み込み時に英語の書式へ戻ります。
- ハードウェアの用語は Windows のその言語の画面（タスクマネージャー、デバイスマネージャー、設定）で使われる語に合わせます。例: ディスク、メモリ、プロセス、サービス、バッテリー。通じる略語（GPU、CPU、RAM）はそのままにします。
- 日本語表の語（点検・診断レポート・テストの記録・パーツぐらし ...）の対応は GLOSSARY.md の 2。各言語でも 1 つの語に決めて、画面ごとに揺らさないでください。

## 5. 長さ

- 画面の幅には限りがあります。**英語の 2 倍を超えない**（超えると `length` の警告が出ます。目安であって禁止ではありませんが、ボタン・列の見出し・メニューは特に短く）。
- 短い名前（`Memory`、`Fan`）は、短く訳します。長くなるなら、その言語で通じる一番短い語を選びます。
- 長くなるのが自然な言語（de、fr、ru）でも、文の意味を削らずに、冗長な言い回しだけを落とします。

## 6. 文の調子

- **控えめで、説明する調子**にします。この製品は「測れたことと、測れなかったこと」を分けて書きます（`[Fact]` と `[Possible]`、「同じ時間帯に起きたことを示すだけで、原因は分かりません」のような書き方）。**断定を強めない・あおらない・宣伝の語（最高の、驚くほど、今すぐ ...）を足さない**。感嘆符を足さない。
- 原文に無い意味を足しません。「〜の可能性があります」を「〜です」に、逆に「〜です」を「〜かもしれません」に変えません。
- 敬体（丁寧な言い方）で、メニューや列の見出しは体言止め・名詞の形にします。その言語で画面に出す文の通例（ドイツ語の Sie など）に合わせ、画面ごとに揺らさないでください。
- 原文が日本語表と英語表で少し違うときは、**両方を読んで、2 つに共通する意味**を訳します。どちらか一方の言い回しに引きずられないこと。迷うなら日本語表の方が画面に合わせた言い換えです。

## 7. 訳す前の確認（10 項目）

1. `{...}` の名前と数が、`placeholders` と同じ。
2. `|` と改行の数が英語と同じ。
3. オプション名・ファイル名・提供元名・`[Possible]` `[Fact]` が元のまま。
4. 複数形は `categories` の形を全部書いた（`#other` を含む）。
5. `{count}` を落としたのは、de・es の `#one` だけ。
6. 英語の 2 倍に収まっている。
7. 英語の文をそのまま写していない（名前・略語を除く）。
8. 製品名・略語・固定の訳語が GLOSSARY.md のとおり。
9. 単位・小数点・温度の書き方がその言語の通例。
10. 調子が控えめで、原文にない意味を足していない。

---

# Instructions for the AI translator (English)

**Translations made with this guide are AI translations and may contain mistakes. They have not been checked by native speakers.** They are embedded, but switching them on is the last step of 0.9.0 (not released; see `docs/review/RELEASE-0.9.0-CHECKLIST.md`).

These are the rules for translating the screens, commands and reports of PC Mieru into German, Spanish, French, Korean, Portuguese (Brazil), Russian and Chinese (Simplified and Traditional). The Japanese part above says the same. For words see [GLOSSARY.md](GLOSSARY.md), for plural forms see [PLURALS.md](PLURALS.md).

## 1. Workflow

```
dotnet run --project tools/i18n-export -- export <tag> [--todo] --out todo.json   # the strings to translate, as JSON
(translate)                                                                # return them in the shape below
dotnet run --project tools/i18n-export -- import <tag> translated.json             # writes i18n/<tag>.json
dotnet run --project tools/i18n-export -- validate <tag> --strict --complete       # check; fix until it exits with 0
```

`<tag>` is one of `de` `es` `fr` `ko` `pt-BR` `ru` `zh-Hans` `zh-Hant`. `ja` and `en` are written in C# and are not translated.

- Each exported item has: `key` (never change it), `en`, `ja`, `placeholders` (the `{...}` names the text needs), `plural`, `categories` (the forms this language needs), `status` (`missing`, `translated`, `stale` = the English changed, `invalid` = fails the check, `damaged`) and `existing` (the current translation).
- For `stale` and `invalid` items read the current `en` and `ja` again and translate afresh; `existing` is only a hint.
- `src` (the fingerprint of the English) is recomputed by the tool from the CURRENT English when importing. You do not write it, and a value you write is not recorded (if the English changed since the export, an `english-changed` warning is shown).

### Shape of the answer

Either of these is accepted; `key` and `t` are enough.

```json
[
  { "key": "gui.nav.overview", "t": "Übersicht" },
  { "key": "cli.kill.multiple", "t": "{count} Prozesse passen zu „{name}“. Es wurde nichts beendet. ..." }
]
```

```json
{ "entries": { "gui.nav.overview": "Übersicht" } }
```

- Use the `key` exactly as exported. Never invent or rename keys.
- Strings that stay as they are (a name, a symbol) are still returned, with the same text in `t`.
- One refused item stops the whole import unless `--partial` is given. Read the `[code]` in the `validate` message and fix it.

## 2. What must not change

1. **Everything in `{...}`**: `{name}`, `{count}`, `{n}`, `{value}`, `{0}`, `{1}` ... Do not touch the braces or the name, and **never add or drop one**, never translate the name (not `{件数}`, not `{ count }`). The word order may change freely, and `{0}` / `{1}` may swap places. A `{...}` that the English does not have fails the check (`placeholders`).
2. **Syntax and names**: `pcmi <command> [options]`, option names (`--elevate`, `--dry-run`, `--yes` ...), file names (`PCMieru.Helper.exe`, `SHA256.txt` ...), event-log provider names (`disk`, `ntfs`, `stornvme`, `volmgr`, `WHEA`, `Kernel-Power`), `[Possible]` and `[Fact]`, `_PKG`. See "Never edit" in GLOSSARY.md.
3. **The number of `|` and of line breaks**: a file filter (`JSON (*.json)|*.json|All files (*.*)|*.*`) is made of pairs separated by `|`. Do not add or remove a `|`; translate only the display part and leave the `*.json` part. The pattern parts such as `*.json` (the odd-numbered parts) may not change at all. A `|` count that differs from the English is a `structure` error and the entry is refused. A text with two lines (`\n`) keeps two lines (a different line-break count is a `structure` warning). Braces must pair up as `{name}`; a leftover one, as in `{count} Elemente {`, is a `structure` error.
   Control characters (tab, carriage return, DEL U+007F, the C1 controls U+0080-009F ...) and invisible characters (U+061C, U+180E, the zero width space U+200B, U+200E/200F, U+2028/2029, U+202A-202E, U+2060-2064, U+2066-2069, U+206A-206F, U+FEFF, U+FFF9-FFFB), fillers that draw nothing (the Hangul fillers U+115F, U+1160, U+3164, U+FFA0), tag characters (U+E0000-E007F) and unpaired surrogates (U+D800-DFFF) that the English does not have are a `control` error. Use `\n` alone for a line break (never U+2028/2029). The zero width joiner and non-joiner (U+200D, U+200C), the variation selectors (U+FE00-FE0F), the no-break space (U+00A0), the ideographic space (U+3000) and the soft hyphen (U+00AD) may be needed by a language's spelling or by emoji and stay allowed. An emoji (a surrogate pair) counts as one character and is fine.
   **A limit (only the check protects you)**: if a translation file is edited by hand and an invisible character gets in, the app still shows it as it is (it does not inspect characters at run time). Only `validate` and `import` stop a `control` problem, so run `validate` after every hand edit and before handing a file over.
   The option and its list of values in the command line help (for example `--lang ja|en`) is not translated. Changing the values (`--lang de|fr`) tells the reader to type something the program refuses, so it is a `literal` error.
4. **Product names and acronyms**: `PC Mieru`, `Parts Life`, MCP, SMBIOS, WHEA, GPU, VRAM ... See GLOSSARY.md, section 1.

## 3. Plural forms (CLDR)

Plurals use the CLDR categories `one`, `few`, `many`, `other`. **Which forms a language needs is fixed**; the table is in PLURALS.md (`pluralCategories` in the export).

| language | forms to write |
|---|---|
| de | `one`, `other` |
| es, fr, pt-BR | `one`, `other` (`many` optional) |
| ru | `one`, `few`, `many`, `other` |
| zh-Hans, zh-Hant, ko | `other` only |

- An item with `plural: true` has a key like `key#one`, `key#few`, `key#many`, `key#other`. Translate each form listed in `categories` as its own item. **`#other` is always required** (a missing form falls back to `#other`).
- The number is the placeholder `{count}`. **`{count}` may be left out only in a form that means exactly one**: `#one` in de and es ("one file"). In fr and pt-BR "one" includes 0, in ru it includes 21 and 101, so keep `{count}`. Keep it in every other form too (ru few and many, de other ...); otherwise the check reports `count`.
- Russian: 1, 21, 101 are `#one`; 2-4, 22-24 are `#few`; 0, 5-20, 25-30 are `#many`; fractions are `#other`. For `{count}` files: 1 -> `#one`, 2 -> `#few`, 5 -> `#many`, 22 -> `#few`.
  ```
  files#one   {count} файл
  files#few   {count} файла
  files#many  {count} файлов
  files#other {count} файла
  ```
- The 0.8.0 English table has no `#` keys; the 31 strings that use `{count}` are all plain keys. A plain key does not change with the number, so write it so that it is correct for any number (in Russian put the number last: "Совпадающих процессов: {count}"). A plain key never loses its `{count}`.

## 4. Units, numbers, hardware terms

- **Follow the convention of the target language.** Write time units (`s`, `min`, `h`, `d`) the way that language normally does (de `Min.` `Std.` `Tg.`, ru `мин` `ч` `с` `дн.`, zh `分钟` `小时` `秒`, ko `분` `시간` `초` ...). The reference is how Windows in that language writes it.
- Temperature is `°C` (`{value} °C`). The Japanese table uses `℃` in places; other languages use `°C`, with the spacing that language normally uses.
- Units of data and power (`MHz`, `MiB/s`, `MB/s`, `GB`, `W`) are not changed or converted (numbers come in through `{...}`).
- A number written inside a sentence (`0.5 s`, `2 min`, `78 °C`, `83 °C`, `200 MB`) uses the decimal separator of the language (`0,5 s`). The number itself must not change (changing a limit temperature changes the meaning).
- `core.fmt.dateTime` is a **.NET date-time format**: do not translate or spell out the letters `yyyy` `MM` `dd` `HH` `mm` `ss`. Only the order and the separators may change (de `dd.MM.yyyy HH:mm:ss`). A value that is not a valid format falls back to the English format when loaded.
- Hardware terms follow the words Windows uses in that language (Task Manager, Device Manager, Settings): disk, memory, process, service, battery. Acronyms people know (GPU, CPU, RAM) stay.
- For the fixed words (Checks, Report, Recording, Parts Life ...) use GLOSSARY.md, section 2, and keep one word per language.

## 5. Length

- Screen space is limited. **Stay within twice the English** (more gives a `length` warning; it is a guide, not a ban, but be shortest in buttons, column headings and menus).
- A short name (`Memory`, `Fan`) gets a short translation. Pick the shortest word that people in that language understand.
- In languages that run long (de, fr, ru) drop padding, not meaning.

## 6. Tone

- **Restrained and explanatory.** The product separates what was measured from what was not (`[Fact]` and `[Possible]`; "this only says they happened in the same time window; the cause cannot be told"). **Do not strengthen a claim, do not alarm, do not add promotional words** (best, amazing, now ...), and no exclamation marks.
- Do not add meaning the source does not have. Do not turn "may" into "is", or "is" into "might".
- Use the polite register that language uses for UI text, and nouns for menus and column headings. Keep one register throughout (for German, the formal Sie).
- When the Japanese and English sources differ a little, read **both** and translate what they have in common. Do not follow one wording. The Japanese is usually the one rephrased for the screen.

## 7. Checklist before returning

1. `{...}` names and count match `placeholders`.
2. `|` and line-break counts match the English.
3. Option names, file names, provider names, `[Possible]` `[Fact]` unchanged.
4. Every form in `categories` is written, `#other` included.
5. `{count}` left out only in de and es `#one`.
6. Within twice the English length.
7. No English sentence copied as it is (names and acronyms excepted).
8. Product names, acronyms and fixed words as in GLOSSARY.md.
9. Units, decimal separators and temperature follow the language.
10. Restrained tone, no meaning added.

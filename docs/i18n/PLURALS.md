# 複数形のカテゴリ表 / Plural categories per language

日本語を先に、英語を後に書きます。 / Japanese first, English after.

この表は `tools/i18n-export` の `PluralPlan` と、アプリが実際に使う `PluralRules`（`src/PcMieru.Core/Localization/PluralRules.cs`）と同じ内容です。
食い違うとテスト（`DocsTests`）が落ちるので、どちらかだけを直さないでください。

## 表

- 必須: その言語の訳で必ず書く形。足りない形は `#other` に落ちるので、書き忘れても動きますが、文が不自然になります。
- 任意: 書いてもよいが、書かなくてよい形。

| tag | required | optional |
|---|---|---|
| de | one, other | - |
| es | one, other | many |
| fr | one, other | many |
| pt-BR | one, other | many |
| ru | one, few, many, other | - |
| zh-Hans | other | - |
| zh-Hant | other | - |
| ko | other | - |

`ja` と `en` は C# の中に書いてあるので、翻訳ファイルはありません。

## 各カテゴリが使われる数（CLDR）

| tag | 規則 |
|---|---|
| de | one: 整数の 1。other: それ以外（0、2、1.5 など） |
| es | one: ちょうど 1。many: 100 万、200 万のようなちょうどの百万単位（この製品は出さない）。other: それ以外 |
| fr | one: 0 と 1（1.5 も one）。many: ちょうどの百万単位。other: それ以外 |
| pt-BR | one: 0 と 1。many: ちょうどの百万単位。other: それ以外 |
| ru | one: 1、21、31、101（11 を除く）。few: 2〜4、22〜24、102〜104（12〜14 を除く）。many: 0、5〜20、25〜30、111〜114。other: 小数 |
| zh-Hans / zh-Hant / ko | other だけ。数で形は変わらない |

ru の例: 1 → `#one`、2 → `#few`、5 → `#many`、11 → `#many`、21 → `#one`、22 → `#few`、1.5 → `#other`。

## 使い方の注意

- 複数形のキーは `key#one` `key#few` `key#many` `key#other` です。`#other` は必ず要ります（足りない形が落ちる先だからです）。
- `{count}` を落としてよいのは「ちょうど 1 を意味する形」だけ、つまり de と es の `#one` です（「1 個のファイル」を「ファイル 1 個」ではなく「1 つのファイル」と書ける）。
  fr・pt-BR の one は 0 も含み、ru の one は 21 や 101 も含むので、`{count}` を残してください。ru の few と many も同じです。
- 英語表では、複数形の群のすべての形の英語が `{count}` を持つ決まりです（持たない形があると `SourceCatalog.Problems` が報告します）。
  万一、英語の `#one` が「One file」のように `{count}` を持たず、同じ群の `#other` が持つとしても、ru・fr・pt-BR の `#one` は `{count}` を書かなければならず（ru の「{count} файл」は通り、「Один файл」は `count` のエラー）、省けるのは de と es の `#one` だけです。
  訳に書けるプレースホルダは、その形の英語のものと、同じ群の `#other` の英語のものまでです。
- 0.8.0 の英語表には `#` つきのキーがまだ無く、`{count}` を使う文は 31 本ありますが、すべて素のキーです。素のキーの `{count}` は、どの言語でも落とせません。
  英語表に `#` つきのキーが増えた時点で、export が形ごとの行を出します。

## English

This table is the same as `PluralPlan` in `tools/i18n-export` and `PluralRules` in the app (`src/PcMieru.Core/Localization/PluralRules.cs`). A test (`DocsTests`) fails when they differ, so change them together.

- required: forms a translation of that language has to write. A missing form falls back to `#other`, so nothing breaks, but the sentence reads badly.
- optional: forms that may be written and may be left out.

`ja` and `en` are written in C#, so they have no translation file.

- A plural key is `key#one`, `key#few`, `key#many`, `key#other`. `#other` is always needed: it is where a missing form falls back to.
- `{count}` may be left out only in a form that means exactly one: `#one` in de and es. In fr and pt-BR "one" includes 0, in ru it includes 21 and 101, so keep `{count}` there (and in every ru few and many).
- In the English table every form of a plural group has `{count}` in its English (`SourceCatalog.Problems` reports a form that does not). Should an English `#one` such as "One file" lack `{count}` while the group's `#other` has it, a ru, fr or pt-BR `#one` still has to write `{count}` (ru "{count} файл" passes, "Один файл" is a `count` error); only the `#one` of de and es may leave it out. A translation may use the placeholders of its own form's English and those of the group's `#other` English, no others.
- The 0.8.0 English table has no `#` keys yet. The 31 strings that use `{count}` are plain keys, and a plain key may never lose its `{count}`. The export emits one row per form once the English table gains `#` keys.

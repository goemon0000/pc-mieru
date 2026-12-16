# PCミエル 0.9.0（多言語）リリース手順書（草案・未公開）

**0.9.0 はまだ公開していません。この文書は、公開する人のための手順書の草案です。** ここに書いてあることは、ブランチ `area/pcm-090-docs`（`area/i18n-090` の 7d8ad1e から）のコードを読んで確かめた内容です。実機では確かめていません。

English: draft release checklist for PC Mieru 0.9.0 (multi-language). 0.9.0 is not released. The statements about code below were checked by reading the branch `area/pcm-090-docs` (from `area/i18n-090` 7d8ad1e), not by running the app.

## 0. 公開してよい条件（これが満たされるまで何も出さない）

オーナーの決まり: **0.8 系の安定の条件が満たされるまで、0.9.0 は公開しない。** 条件は「0.8 系を続けて 2 回出して、その 2 回とも、落ちる・消える・画面が真っ白になる、のどれかの修正を含まないこと」。

- [ ] 0.8.x の直近の 2 つの版が、上の修正を含んでいない（版ごとの `docs/RELEASE-NOTES.md` の変更の節で見る）。
- 2026-12-16 時点の `docs/RELEASE-NOTES.md` の最新は 0.8.4 です。0.8.3 は一部の PC で起動できず自動で 0.8.2 に戻った版で、0.8.4 はその原因を特定していません（起動の失敗の理由を記録する版）。「続けて 2 回」をどの版から数えるかは、この文書では決めません。オーナーに確かめてください。
- 条件が満たされていなければ、以下の手順は「準備」までにして、タグ（`vX.Y.Z`）は打たない。

## 1. 言語を有効にする（コードの変更。docs の担当外）

言語の訳の JSON（`src/PcMieru.Core/Localization/i18n/<tag>.json`）はこのブランチに入っていますが、**まだ有効にしていません。** 有効にする場所は 1 つです。

- [ ] `src/PcMieru.Core/Localization/Strings.cs` の `ProvidedSet` を、`[Language.Ja, Language.En]` から、10 言語（ja・en・zh-Hans・zh-Hant・ko・es・pt-BR・de・fr・ru）に変える。`Language.Qps`（擬似ロケール）は入れない。
- [ ] 試験 `Only_japanese_and_english_are_switched_on_in_this_release`（`tests/PcMieru.Core.Tests/Localization/TranslationOverlayTests.cs`）を、同じ変更の中で、意図して書き換える。今の中身は「8 言語は有効でない・OS の言語でも英語になる・選べない・コマンドラインが断る」を確かめているので、反対の内容（8 言語が有効で、OS の言語から既定になる）に置き換える。試験を消さない。
- [ ] ほかにも、`ja と en だけ` を前提にした確認がある。`ProvidedSet` を変えると赤くなるので、1 つずつ意図を見て直す（grep の結果）:
  - `tests/PcMieru.Core.Tests/Localization/DefaultLanguageTests.cs`（78 行目付近）
  - `tests/PcMieru.Core.Tests/Localization/LanguageTagsTests.cs`（131 行目と 164 行目付近。`de` が「まだ提供されていません」になる前提）
  - `tests/PcMieru.Cli.Tests/CliLanguageTests.cs`（51・137・138・172 行目付近。`de`・`pt_br` を断る前提）
  - `tests/PcMieru.Gui.Tests/GuiLanguageTests.cs`（114 行目付近）

### 1.1 `ProvidedSet` を変えるだけでは足りないところ（コードを読んで分かったこと）

依頼の前提の「言語の選択欄に 10 言語が出る」は、**`ProvidedSet` を変えるだけでは成り立ちません。** 次はコードの変更が別に要ります。

- [ ] **設定ページの言語の選択欄**（`src/PcMieru.Gui/Pages/SettingsPage.cs`）は、`日本語` と `English` の 2 つを直接書いていて（280 行目付近）、選んだときの処理も 0 番と 1 番だけを言語として扱います（124〜130 行目付近）。`ProvidedLanguages` を読んでいません。10 言語を出すには、この欄と選んだときの処理を作り直す必要があります。各言語の名前は、その言語自身の書き方（日本語・English・简体中文・繁體中文・한국어・Español・Português (Brasil)・Deutsch・Français・Русский など）にするのが一般的ですが、表記はこの文書では決めません。文字列の直書きは `i18n-ok: endonym` の印で番人（I18nGuard）を通している箇所です。
- [ ] **パーツぐらしの窓（`src/PcMieru.Party/PartyArgs.cs`）の `--lang`** は、`ja` と `en` だけを受け付け、それ以外は「--lang must be ja or en」で断ります（70〜80 行目付近）。窓の言語の型 `PartyLanguage` も 2 つだけです。この窓を 10 言語にするかどうかを決めてください。しないなら、新しい言語の OS では、この窓だけ 2 言語のままになることを既知の限界に書く。
- [ ] **MCP の `get_windows_admin_guidance`**（`src/PcMieru.Cli/Mcp/WindowsAdminGuidanceTool.cs`）は、検査（`Strings.CheckSelectable`）と入力の定義（`enum`）は `ProvidedLanguages` から作るので、`ProvidedSet` を変えると 10 個のタグを受け付けるようになります。ところが、返す案内文は `chosen == Language.Ja ? 日本語 : 英語` の 2 択（74 行目付近）で、固定の案内文は日本語と英語しか持っていません。**そのまま変えると、`language: "de"` は受け付けられ、英語の案内文が返ります。** 入力の説明（`description`）も「Default Japanese (ja); en for English.」のままです。どう扱うか（`de` などを断る・英語で返すと説明に書く・案内文を訳す）を決めてから変える。
- [ ] CLI の一部（`CliLabels.cs`・`ProcCommand.cs`）は、日本語か、それ以外（英語）かで文を選ぶ作りです。訳の表を引く文字列とは別なので、新しい言語では英語になる箇所が残ります。どの文が対象かは、次の確認で洗い出す。

### 1.2 `ProvidedSet` を変える前後で、MCP の `language` が返すもの

MCP の `get_windows_admin_guidance` の `language`（値は前後の空白・大文字小文字を区別しない。`pt_br` の書き方も `pt-BR` と読む）:

| 渡す値 | 今のブランチ（`ProvidedSet` = ja・en） | `ProvidedSet` を 10 言語にした後 |
|---|---|---|
| `ja` / `en`（` EN ` なども） | 受け付ける | 受け付ける（変わらない） |
| `de` / `fr` / `pt-BR` など 8 言語 | 断る: `language 'de' is not available yet (この言語はまだ提供されていません); use ja or en`（`isError`） | 受け付ける。ただし 1.1 のとおり、返す案内文は英語 |
| `qps` / `qps-ploc` | 断る: `language must be ja or en` | 断る: `language must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru`（文の最後の列は `ProvidedSet` の並び順） |
| 知らない語（`klingon` など、3〜16 文字） | 断る: `language must be ja or en` | 断る: 上と同じ、10 個の列の文 |
| 17 文字以上 | 断る: `argument 'language' is longer than 16 characters`（長さの検査が先） | 変わらない |

- 「まだ提供されていません」の文（`core.lang.notavailable`）は、全部の言語を有効にした後は、実際の使い方では出なくなります（`qps` は `must be ...` になる）。文と試験は残しておいてよい（`Strings.UseOverlay` を使う試験や、将来の言語の追加のため）。
- `docs/MCP.md` の `language` の説明（116〜117 行目）は、今のブランチの動きを書いています。公開のときに、上の表の右の列に合わせて直す。草案の置き換え文は、`docs/MCP.md` の同じ場所の下に「0.9.0（草案・未公開）」として足してあります。

## 2. 公開前の確認

- [ ] 8 つの訳の JSON が、すべて完全であること（`tools/i18n-export` の `validate <tag> --strict --complete` が 8 言語とも 0 で終わる。コミット 040926d の「8 言語のファイルは完全であること」の試験も通る）。
- [ ] 言語の選択欄に、10 言語がすべて出る。選ぶと画面が切り替わり、`gui.ini` の `language=` に正しいタグが書かれ、再起動後も残る（1.1 の変更の後）。
- [ ] `--smoke`（全ページを言語ごと・テーマごとに開いて、文字の欠け・ずれを調べる）を、新しい 8 言語でも流す。擬似ロケール `qps` の「文字が切れる箇所」の一覧と合わせて、増えていないこと。
- [ ] 実際のロケールで目で見る確認（下の「3. 実機で未確認のこと」）。

## 3. 実機・実際のロケールで、まだ開いたままの確認

以下は、このブランチの作業の報告から引いた項目です。コードや訳のファイルで私が確かめた物ではありません。

- [ ] 簡体字中国語（zh-Hans）: CPUID の表記。
- [ ] 韓国語（ko）: 「보통 초과」「보통 미만」の言い方。
- [ ] フランス語（fr）: 「Mode efficacité」の言い方。
- [ ] スペイン語（es）: 英語の 2 倍より長い表示が 42 件ある。画面で切れないかを実機の表示で見る（`--smoke` の結果と合わせて）。

訳は AI が作り、AI が見直しました（`git log` の `first draft … (codex …; unreviewed)` と `… review fixes (… Opus review)`）。**その言語を母語とする人による確認の記録は、このリポジトリにありません。**

## 4. 公開の作業（公開の条件を満たしたあと）

- [ ] 版の番号はタグ（`vX.Y.Z`）で決まる。`docs/RELEASE-NOTES.md` の `## 0.9.0（草案・未公開）` を、`## 0.9.0` に直し、「草案」の注意書きと、公開までの注意（この節の「この節は草案です」）を消す。文は公開の時点の実際に合わせて書き直す（1.1 でコードを変えた分、特に「設定ページの選択欄」と MCP の説明）。
- [ ] `docs/MCP.md` の `language` の説明を、公開した後の動きに合わせる（1.2）。
- [ ] **b0 に「多言語対応の版」の知らせを出す。** b0 は版の知らせを送る場所（リリース通知の窓口）。この文書では手順の 1 つとして書くだけで、文面は決めません。
- [ ] **web-autoai.com の `/pc-mieru` のページの言語の一覧を直す。** このページの中身は、このリポジトリにありません（`docs/SPEC.md` 308 行目: 紹介ページ `/tools/pc-mieru` は web-autoai.com の内部 Git で扱う。`docs/unify/DESIGN-C.md` には `/pc-mieru#party` の転送の話がある）。ページの直しは web-autoai 側の手順（内部 Git → 点検 → mark-reviewed → remote-build）に従うこと。ページには「日本語・英語」と書いてある箇所があるはずなので、8 言語を足し、「訳は AI が作っていて、誤りを含むことがある」と書く。
- [ ] GitHub の Release の本文は `generate_release_notes: true`（`.github/workflows/release.yml`）で自動に作られる。`docs/RELEASE-NOTES.md` の節は、この本文には自動では入らない。必要なら Release の本文に貼る。

## 5. 既知の限界（公開のときに、そのまま知らせること）

- **訳は AI が作っています。誤りを含むことがあります。** ネイティブの話者による確認はしていません。画面の文字が長くて切れる箇所が残っているかもしれません（3 の es の件）。
- **すでに言語を保存している人は、その言語のままです。** 0.8.x は、設定を保存するたびに `gui.ini` へ `language=` を書きます。なので、ドイツ語などの OS で 0.8.x を使い、一度でも設定を保存した人は、0.9.0 にしても英語のままです（設定ページで変えるまで）。`gui.ini` が無い人（設定を保存したことがない人）は、0.9.0 で初めて OS の言語が既定になります。
- `pcmi`（CLI と MCP）は `gui.ini` を読みません。`--lang` が無ければ OS の言語で決まるので、GUI の保存した言語と、CLI の言語が違うことがあります（0.8.x の ja・en でも同じ作り）。
- 擬似ロケール `qps`（`qps-ploc`）は開発者と smoke のための物です。**既定になることはなく、選択欄の選択肢にも入れません。** `--lang qps` は CLI と GUI の起動引数だけで使えます（MCP は断ります）。
- OS の言語から既定を決める対応は `LanguageTags.FromCultureName`: `zh-TW` `zh-HK` `zh-MO` `zh-Hant*` は zh-Hant、`zh-CN` `zh-SG` `zh-Hans*` と地域のない `zh` は zh-Hans、`pt-*` は全部 pt-BR、`ja` `ko` `es` `de` `fr` `ru` は最初の語で決まる。それ以外の言語は英語。ある言語が `ProvidedSet` に無いときは、近い言語にならず英語になる（例: zh-Hant が無ければ zh-TW は英語）。
- 訳の長さ・語の選びは、実機の目視でまだ全部は見ていない（3）。

# PCミエル 0.9.0（多言語）リリース手順書（公開済み・記録として残す）

**0.9.0 は 2026-12-19 に公開しました（タグ `v0.9.0`・main `fd4a612`）。この文書は公開前に書いた手順書の草案で、書いてある「まだ」は公開前の時点のものです。実際に確かめた結果は RELEASE-NOTES の 0.9.0 の節にあります。** ここに書いてあることは、ブランチ `area/pcm-090-docs`（`area/i18n-090` の 54812e8 で確かめた）のコードを読んで確かめた内容です。実機では確かめていません。

**公開に使う枝と sha（公開する人が、公開の直前に書く）**: 枝 `__________`、sha `__________`。**2 節の確認は、ここに書いた sha で行います。** 54812e8 で確かめた結果は、その sha の確認の代わりにはなりません。`area/i18n-090` には、この枝（`area/pcm-090-docs`）に無いコミットが 6 つあります（2026-12-17 時点: 263163c の de・fr・ko・ru・zh-Hans・zh-Hant の訳の直し 60 キー、d7a1654 の pt-BR・es の訳の直し、c093425 と d9a6ad3 の UiFit 試験の下限の変更、a8297de の試験の追加、b37c36b の文書の枝の取り込み）。訳の中身とその試験は、この 6 つで変わっています。この枝のまま 2 節を流すと、直す前の訳を確かめることになります。

English: draft release checklist for PC Mieru 0.9.0 (multi-language). 0.9.0 was released on 2026-12-19 (tag v0.9.0, main fd4a612); this text was written before that and is kept as a record. The statements about code below were checked by reading the branch `area/pcm-090-docs` (checked against `area/i18n-090` 54812e8), not by running the app. The branch and sha to publish from are written in the blank above; the checks in section 2 are run on that sha. `area/i18n-090` has six commits that this branch does not (263163c, d7a1654, c093425, d9a6ad3, a8297de, b37c36b).

## 0. 公開してよい条件（これが満たされるまで何も出さない）

オーナーの決まり: **0.8 系の安定の条件が満たされるまで、0.9.0 は公開しない。** 条件は「0.8 系を続けて 2 回出して、その 2 回とも、落ちる・消える・画面が真っ白になる、のどれかの修正を含まないこと」。

- [ ] 0.8.x の直近の 2 つの版が、上の修正を含んでいない（版ごとの `docs/RELEASE-NOTES.md` の変更の節で見る）。
- 2026-12-16 時点の `docs/RELEASE-NOTES.md` の最新は 0.8.4 です。0.8.3 は一部の PC で起動できず自動で 0.8.2 に戻った版で、0.8.4 はその原因を特定していません（起動の失敗の理由を記録する版）。「続けて 2 回」をどの版から数えるかは、この文書では決めません。オーナーに確かめてください。
- 条件が満たされていなければ、以下の手順は「準備」までにして、タグ（`vX.Y.Z`）は打たない。ここでいう「準備」は、**0.9.0 用の枝を作ること、2 節の確認の段取りをすること、までです。1 節の `ProvidedSet` の変更は含みません**（1 節は 0 節を満たした後。次の項目）。
- **条件（0.8 系が続けて 2 回、落ちる・消える・画面が真っ白になる、のどれかの修正を含まない）を満たすまで、`Strings.ProvidedSet` は `[Language.Ja, Language.En]` のままにします。** 次の 1 節の変更は、条件を満たすまで、`main` にも、0.8.x のタグを打つ枝にも入れません（入れると 0.8.x の版が 10 言語を有効にして出てしまい、0.8 系の安定の条件そのものが崩れます）。**1 節は、この 0 節を満たした後に行います。**「準備として先に `main` へ入れてよい」とは読まないでください。1 節の変更は、0.9.0 を出すための枝の上でだけ行い、その枝を `main` へ入れるのは公開の直前です。

## 1. 言語を有効にする（コードの変更。docs の担当外）

**この節は 0 節を満たした後に行います。** 0 節が満たされていない間は、`main` にも 0.8.x のタグを打つ枝にも、この節の変更を入れません（`ProvidedSet` は ja と en のまま）。

言語の訳の JSON（`src/PcMieru.Core/Localization/i18n/<tag>.json`）はこのブランチに入っていますが、**まだ有効にしていません。** 有効にする場所は 1 つです。

- [ ] `src/PcMieru.Core/Localization/Strings.cs` の `ProvidedSet` を、`[Language.Ja, Language.En]` から、10 言語（ja・en・zh-Hans・zh-Hant・ko・es・pt-BR・de・fr・ru）に変える。`Language.Qps`（擬似ロケール）は入れない。
- [ ] 試験 `Only_japanese_and_english_are_switched_on_in_this_release`（`tests/PcMieru.Core.Tests/Localization/TranslationOverlayTests.cs`）を、同じ変更の中で、意図して書き換える。今の中身は「8 言語は有効でない・OS の言語でも英語になる・選べない・コマンドラインが断る」を確かめているので、反対の内容（8 言語が有効で、OS の言語から既定になる）に置き換える。試験を消さない。
- [ ] ほかにも、`ja と en だけ` を前提にした確認がある。`ProvidedSet` を変えると赤くなるので、1 つずつ意図を見て直す。行番号は 2026-12-17 時点の `area/pcm-090-docs` のもので、ずれます。次のコマンドは、下の一覧のほとんどを拾います（流して、2026-12-17 時点で、下の一覧のファイルと `TranslationOverlayTests.cs` の合わせて 10 ファイルが出ることを確かめた。`Items.Count` は、10・11 項目を前提にした新しい試験の行も拾う）:

    `git grep -nE 'ProvidedLanguages|not available yet|must be ja or en|IsProvided\(|\["ja", "en"\]|"--lang", "de"|Items\.Count' -- 'tests/*Language*Tests.cs' 'tests/*TranslationOverlayTests.cs'`

  **ただし、このコマンドも一部しか拾えません**（別の書き方の確認や、試験名・変数名で言語を決めている確認は出ない）。**一覧と、`ProvidedSet` を変えた後の全試験の結果（赤になった試験）を合わせて見てください。** 全試験が緑になるまで、1 節は終わりません。

  - `tests/PcMieru.Core.Tests/Localization/DefaultLanguageTests.cs`（78 行目付近）
  - `tests/PcMieru.Core.Tests/Localization/LanguagePickerTests.cs`（62・80 行目の `Assert.False(Strings.IsProvided(Language.De))`。今の `ProvidedSet` では de が無い前提。126・127 行目の `klingon` と `qps` が「must be ja or en」）
  - `tests/PcMieru.Core.Tests/Localization/LanguageTagsTests.cs`（131 行目と 161 行目付近。`de` が「まだ提供されていません」になる前提。161 行目は `klingon` が「must be ja or en」）
  - `tests/PcMieru.Cli.Tests/CliLanguageTests.cs`（51・73・137・138・139・172 行目付近。`de`・`pt_br` を断る前提。73 行目は「option '--lang' must be ja or en」、139 行目は `qps`。111 行目は MCP の入力の定義の `enum` が `["ja", "en"]` の前提）
  - `tests/PcMieru.Gui.Tests/GuiLanguageTests.cs`（106 行目の `"--lang", "de"` を断る前提、114 行目付近）
  - `tests/PcMieru.Cli.Tests/McpAdminGuidanceLanguageTests.cs`（32 行目の `Assert.Equal(["ja", "en"], ...)` と、8 言語が今は `IsError` の前提）
  - `tests/PcMieru.Party.Core.Tests/Import/PartyArgsLanguageTests.cs`（31・38 行目「--lang must be ja or en」、56 行目「is not available yet」、75 行目 `de` を断る前提）
  - `tests/PcMieru.Gui.Tests/SettingsLanguagePickerTests.cs`（61〜90 行目。今の 2 項目・`de` が余分の 1 項目になる前提。73・90 行目の `Items.Count`）
  - `tests/PcMieru.Gui.Tests/SettingsLanguageBoxTests.cs`（44・60・130 行目。項目数 2・3 の前提）

### 1.1 `ProvidedSet` を変えるだけでは足りないところ（コードを読んで分かったこと）

`ProvidedSet` を 10 言語にすると、設定ページの言語の選択欄（`ProvidedLanguages` から作る）は 10 言語になります。次の点は、`ProvidedSet` を変えても英語・2 言語のまま残ります。

- [ ] **`area/mcp-language-desc` の f0e4239（`WindowsAdminGuidanceTool` の `language` の説明文）を取り込む。** このブランチのコードの説明文は古いまま（「Language for the instructions. Default Japanese (ja); en for English.」）です。`docs/RELEASE-NOTES.md` の 0.9.0 節（`language` の項目）は、f0e4239 の文を「公開する版の文」として書いています。**取り込んだ後の実際の文に合わせて、`docs/RELEASE-NOTES.md` と `docs/MCP.md` を確かめて直す。** 取り込まないと、リリースノートが言い切っている文と、出る文がずれます。
- [ ] **`pcmi` のヘルプの `--lang ja|en`** を 10 言語に合わせる。`src/PcMieru.Cli/CliText.cs` 12 行目の `cli.help.globals`（日本語と英語の既定の文）と、8 つの訳の JSON（`src/PcMieru.Core/Localization/i18n/*.json`）にある同じキーの訳が、どれも `--lang ja|en` と書いています。あわせて、コメントの `src/PcMieru.Party/PartyArgs.cs` 49 行目（「today ja or en」）と `src/PcMieru.Cli/CliApp.cs` 269 行目（「--lang ja|en」）も直す。確かめるコマンド: `git grep -n "lang ja|en" -- src`
- [ ] **設定ページの言語の選択欄**（`src/PcMieru.Gui/Pages/SettingsPage.cs`）は `LanguageTags.PickerEntries(Strings.ProvidedLanguages)` から作られ、言語で選びます（f52a4c6）。表記はその言語自身の書き方（`LanguageTags.cs` の `Endonyms`: 日本語・English・简体中文・繁體中文・한국어・Español・Português (Brasil)・Deutsch・Français・Русский）。コードの変更は要りません。`ProvidedSet` を変えたあと、`SettingsLanguagePickerTests` の 10 言語の試験が通ることと、実機で 10 項目が出ることを見る。
- [ ] **パーツぐらしの窓（`src/PcMieru.Party/PartyArgs.cs`）の `--lang`** は `Strings.CheckSelectable` で検査します（b985a17）。`ProvidedSet` を 10 言語にすると 10 個とも受け付けますが、窓の文は日本語と英語しか無く（`PartyLanguage`）、`ja` 以外はすべて英語になります（`PartyArgs.ForLanguage`）。これを既知の限界（5）とリリースノートに書く。
- [ ] **MCP の `get_windows_admin_guidance`**（`src/PcMieru.Cli/Mcp/WindowsAdminGuidanceTool.cs`）は、検査（`Strings.CheckSelectable`）と入力の定義（`enum`）は `ProvidedLanguages` から作るので、`ProvidedSet` を変えると 10 個のタグを受け付けるようになります。返す案内文は `japanese` かどうかの 2 択（74 行目付近）で、固定の案内文は日本語と英語しか持っていません。**そのため、`language: "de"` は受け付けられ、英語の案内文が返ります。** 英語で返す動きは試験で固定済み（`McpAdminGuidanceLanguageTests`）。残るのは、入力の説明（`description`、53 行目付近）が「Default Japanese (ja); en for English.」のままなので、その文を直すこと。
- [ ] CLI の一部（`CliLabels.cs`・`ProcCommand.cs`）は、日本語か、それ以外（英語）かで文を選ぶ作りです。訳の表を引く文字列とは別なので、新しい言語では英語になる箇所が残ります。対象の文は、次のコマンドで洗い出せます（`CliLabels.cs` と `ProcCommand.cs` で、言語から日本語かどうかを調べて文を選んでいる箇所）: `git grep -n "Language.Ja" -- src/PcMieru.Cli/CliLabels.cs src/PcMieru.Cli/Commands/ProcCommand.cs`（2026-12-17 時点で `CliLabels.cs` 234・238 行目、`ProcCommand.cs` 143 行目）。結果が増えていれば、その箇所もここに足す。

### 1.2 `ProvidedSet` を変える前後で、MCP の `language` が返すもの

MCP の `get_windows_admin_guidance` の `language`（**サーバー側は**、値の前後の空白・大文字小文字を区別せず、`pt_br` の書き方も `pt-BR` と読む。ただし、ツールの入力の定義（`enum`）に並ぶのは正確なタグ（`pt-BR` など）だけです。`enum` を先に検査する MCP クライアントは、` EN `・`PT-BR`・`pt_br` を、サーバーに届く前に断ることがあります。説明文が「pt_br は読める」と言うのは、サーバーが許容するという意味です）:

| 渡す値 | 今のブランチ（`ProvidedSet` = ja・en） | `ProvidedSet` を 10 言語にした後 |
|---|---|---|
| `ja` / `en`（` EN ` なども） | 受け付ける | 受け付ける（変わらない） |
| `de` / `fr` / `pt-BR` など 8 言語 | 断る: `language 'de' is not available yet (この言語はまだ提供されていません); use ja or en`（`isError`） | 受け付ける。ただし 1.1 のとおり、返す案内文は英語 |
| `qps` / `qps-ploc` | 断る: `language must be ja or en` | 断る: `language must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru`（文の最後の列は `ProvidedSet` の並び順） |
| 知らない語（`klingon` など、3〜16 文字） | 断る: `language must be ja or en` | 断る: 上と同じ、10 個の列の文 |
| 1〜2 文字の語（`ja`・`en` 以外。`x`・`xx` など）、空文字、空白だけ | 断る: `language must be ja or en`（知らない語と同じ。`McpTools.cs` の `Text` は長さの上限しか見ず、`LanguageTags.TryParse` が空・空白だけ・知らない語を同じく false にする） | 断る: 上と同じ、10 個の列の文 |
| 17 文字以上 | 断る: `argument 'language' is longer than 16 characters`（長さの検査が先） | 変わらない |

- 「まだ提供されていません」の文（`core.lang.notavailable`）は、全部の言語を有効にした後は、実際の使い方では出なくなります（`qps` は `must be ...` になる）。文と試験は残しておいてよい（`Strings.UseOverlay` を使う試験や、将来の言語の追加のため）。
- `docs/MCP.md` の `language` の説明（116〜117 行目）は、今のブランチの動きを書いています。公開のときに、上の表の右の列に合わせて直す。草案の置き換え文は、`docs/MCP.md` の同じ場所の下に「0.9.0（草案・未公開）」として足してあります。

## 2. 公開前の確認

- [ ] **この節の確認は、冒頭に書いた「公開に使う枝と sha」で行う**（この枝のままではなく）。以下も同じです。
- [ ] 8 つの訳の JSON が、すべて完全であること（`tools/i18n-export` の `validate <tag> --strict --complete` が 8 言語とも 0 で終わる。`tests/PcMieru.I18nExport.Tests/ValidateTests.cs` の `A_shipped_file_is_complete`（8 言語のファイルは完全であること）も、`The_default_overlay_reads_every_shipped_file_without_a_complaint_and_falls_back_to_english`（`TranslationOverlayTests.cs`）も通る）。
- [ ] 言語の選択欄に、10 言語がすべて出る。選ぶと画面が切り替わり、`gui.ini` の `language=` に正しいタグが書かれ、再起動後も残る（`ProvidedSet` を変えた後）。
- [ ] 8 言語の画面の収まりを、`tests/PcMieru.Gui.Tests/UiFitReportTests.cs`（`Fit_report_for_the_eight_new_languages_and_the_baselines`。環境変数 `PCM_FIT_REPORT` に出力先を入れると UTF-8 の報告を書く。見つけても失敗にはしない）で出し、切れる箇所を確かめる。擬似ロケール `qps` は `PseudoLocaleLayoutTests` が見る。`--smoke` は ja と en しか歩かない（`src/PcMieru.Gui/Smoke/SmokeRun.cs` 292 行目付近）ので、8 言語の確認にはならない。`--smoke` は ja・en の確認として従来どおり流す。**`UiFitReportTests` は、公開に使う枝の先頭で流す。** この枝の `UiFitReportTests.cs` 41 行目は、描いた文字の数が 1000 を超えること（`Drawn > 1000`）を求めますが、`area/i18n-090` では下限が 900 に下がっています（c093425。描く数はその PC で集めた画面のデータで変わり、観測の最小は 967）。この枝のまま流すと、他の PC で赤くなることがあります。
- [ ] 実際のロケールで目で見る確認（下の「3. 実機で未確認のこと」）。

## 3. 実機・実際のロケールで、まだ開いたままの確認

以下は、このブランチの作業の報告から引いた項目です。コードや訳のファイルで私が確かめた物ではありません。

- [ ] 簡体字中国語（zh-Hans）: CPUID の表記。
- [ ] 韓国語（ko）: 「보통 초과」「보통 미만」の言い方。
- [ ] フランス語（fr）: 「Mode efficacité」の言い方。
- [ ] スペイン語（es）: 英語の 2 倍より長い表示が残っている可能性がある（数え直していない。件数は、4ffa608 で 7 件を縮める前の数え方しか無いので、ここには書かない。数え直すには `dotnet run --project tools/i18n-export -- validate es --strict`）。画面で切れないかを実機の表示で見る（`UiFitReportTests` の報告と合わせて）。

訳は AI が作り、AI が見直しました（`git log` の `first draft … (codex …; unreviewed)` と `… review fixes (… Opus review)`）。**その言語を母語とする人による確認の記録は、このリポジトリにありません。**

## 4. 公開の作業（公開の条件を満たしたあと）

- [ ] 版の番号はタグ（`vX.Y.Z`）で決まる。`docs/RELEASE-NOTES.md` の `## 0.9.0（草案・未公開）` を、`## 0.9.0` に直し、「草案」の注意書きと、公開までの注意（この節の「この節は草案です」）を消す。文は公開の時点の実際に合わせて書き直す（1.1 でコードを変えた分、特に MCP の説明）。
- [ ] `docs/MCP.md` の `language` の説明を、公開した後の動きに合わせる（1.2）。
- [ ] **b0 に「多言語対応の版」の知らせを出す。** b0 は版の知らせを送る場所（リリース通知の窓口）。この文書では手順の 1 つとして書くだけで、文面は決めません。
- [ ] **web-autoai.com の `/pc-mieru` のページの言語の一覧を直す。** このページの中身は、このリポジトリにありません（`docs/SPEC.md` 308 行目: 紹介ページ `/tools/pc-mieru` は web-autoai.com の内部 Git で扱う。`docs/unify/DESIGN-C.md` には `/pc-mieru#party` の転送の話がある）。ページの直しは web-autoai 側の手順（内部 Git → 点検 → mark-reviewed → remote-build）に従うこと。ページには「日本語・英語」と書いてある箇所があるはずなので、8 言語を足し、「訳は AI が作っていて、誤りを含むことがある」と書く。
- [ ] GitHub の Release の本文は `generate_release_notes: true`（`.github/workflows/release.yml`）で自動に作られる。`docs/RELEASE-NOTES.md` の節は、この本文には自動では入らない。必要なら Release の本文に貼る。

## 5. 既知の限界（公開のときに、そのまま知らせること）

- **訳は AI が作っています。誤りを含むことがあります。** ネイティブの話者による確認はしていません。画面の文字が長くて切れる箇所が残っているかもしれません（3 の es の件）。
- **すでに言語が保存されている人は、その言語のままです。** 0.8.x は、設定を変えたときと画面を閉じるたび（`MainForm.OnFormClosing` の `Settings.Save()`）に `gui.ini` へ `language=` を書きます。なので、ドイツ語などの OS で 0.8.x を一度でも起動して閉じた人は、0.9.0 にしても英語のままです（設定ページで変えるまで）。OS の言語が既定になるのは `gui.ini` が無い人だけです。`gui.ini` が無いのは「0.8 系を使ったことがない人」とは限りません: これまでに公開したどの版も `language=` を書き、閉じるときに保存します（`GuiSettings.cs` の `language=` の行と `MainForm.OnFormClosing` の `Settings.Save()` を、v0.1.0・v0.2.0・v0.4.0・v0.5.0・v0.6.0 の各タグで確かめた。v0.3.0 のタグは無い。0.6.1 以降は v0.6.1・v0.7.0・v0.8.0 のタグと今のコードで確かめた）。なので、**以前の版を一度でも使って閉じた人**は、保存された言語のままです。
- `pcmi`（CLI と MCP）は `gui.ini` を読みません。`--lang` が無ければ OS の言語で決まる（MCP の `get_windows_admin_guidance` の `language` は除く。省略したときの既定は `ja` で、OS の言語は見ない）ので、GUI の保存した言語と、CLI の言語が違うことがあります（0.8.x の ja・en でも同じ作り）。
- パーツぐらしの窓（`PartyLanguage`）、`get_windows_admin_guidance` の案内文、`pcmi` の一部の表示（`CliLabels.cs`・`ProcCommand.cs` の ja か英語かの 2 択）は日本語と英語しか無く、新しい言語では英語になります。
- 擬似ロケール `qps`（`qps-ploc`）は開発者と smoke のための物です。**既定になることはなく、選択欄の選択肢にも入りません**。ただし、`--lang qps` で通常に起動して閉じると `gui.ini` に `qps-ploc` が残り（`--smoke`・`--measure`・`--fakes` の起動は設定ファイルを書きません。`Program.cs` 114 行目付近）、次の起動以降も、設定ページで別の言語を選び直すまで擬似ロケールのままです（`SettingsPage.ShowLanguage` が、選択欄にタグを表示用に 1 つ足します）。`--lang qps` は CLI と GUI の起動引数だけで使えます（MCP は断ります）。
- OS の言語から既定を決める対応は `LanguageTags.FromCultureName`: `zh` の 2 つ目以降の部分に `hans`・`chs` があれば zh-Hans（先に見る。なので `zh-Hans-HK` は zh-Hans）、なければ `hant`・`cht`・`tw`・`hk`・`mo` のどれかがあれば zh-Hant（`zh-TW` `zh-HK` `zh-MO` `zh-Hant*` `zh-CHT`）、どれも無ければ zh-Hans（地域のない `zh`、`zh-CN` `zh-SG`、`zh-MY` など他の `zh-*`、`zh-CHS`）、`pt-*` は全部 pt-BR、`ja` `ko` `es` `de` `fr` `ru` は最初の語で決まる。それ以外の言語は英語。ある言語が `ProvidedSet` に無いときは、近い言語にならず英語になる（例: zh-Hant が無ければ zh-TW は英語）。
- 訳の長さ・語の選びは、実機の目視でまだ全部は見ていない（3）。

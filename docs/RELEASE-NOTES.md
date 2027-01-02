# PCミエル の版ごとの変更

新しい版が上です。この表は 0.6.1 から書いています。それより前の版は GitHub の Releases ページを見てください。版の番号はタグ（`vX.Y.Z`）で決まります。このファイルは番号を決めません。

「（草案・未公開）」と付いた節は、まだ公開していない版の下書きです。公開した版ではありません。

English: the changes per version, newest first. This file starts at 0.6.1; earlier versions are on the GitHub Releases page. The version number comes from the tag (`vX.Y.Z`), not from this file.

A section marked "(draft, not released)" is a draft of a version that has not been published.

## USB 版 0.10.1-preview.2（試用版・2027-01-02）

- 終わり方を「保存して終了」の 1 つにまとめました。保存できなかった時は、保存したとは出しません。
- ホームの画面に、データを消去する画面の開き方（起動メニューの「Erase drives」）を書きました。
- 検査で判定できなかった時に、「次に確かめる所」を出します。
- CPU の検査で問題が出た時は、続けて負荷をかけません。ドライブの自己診断が異常を知らせている時は、再検査を控えて、データのバックアップがあるか確かめるよう案内します。
- 電源につないでいるのに、負荷の間に電池が減った時に知らせます。
- 説明書と結果のフォルダーに、目的ごとの最初の手順を書きました。
- データの消去を確かめたのは、前の版と同じく仮想の PC だけです。

English (preview): one "Save and finish" that never claims a save that failed, where to find the erase screen, what to check next where a check could not tell, no further load after a processor fault, advice to hold off and check for a backup when a drive reports trouble, and a notice when the battery empties while plugged in. Erasing has still been tried in virtual PCs only.

## USB 版 0.10.1-preview.1（試用版・2027-01-02）

USB メモリから起動して PC を検品する版です。PC ミエル本体とは別に、`usb-v` で始まるタグで配ります。本体の自動更新では入りません。

- CPU・メモリ・ドライブ・温度などの計測と検査をします。キーボード（Fn キーを含む）・タッチパッド・画面・音・マイク・カメラ・端子は、画面を見ながら人が確かめます。
- 検査の結果は USB メモリに残ります。中古販売のページの「USB の結果を開く」で読めます。有線か無線で本体とつなぐこともできます。
- データの消去もできますが、確かめたのは仮想の PC だけです。本物の PC ではまだ試していません。
- 使い方・確かめた範囲・感想の送り先は、ZIP の中の `README.txt` にあります。

English (preview): an edition that starts a PC from a USB stick and checks it. It is published separately, under tags that start with `usb-v`, and the app does not update to it. Erasing has been tried in virtual PCs only, never on a real PC. See `README.txt` inside the ZIP for how to use it, what was checked, and where to send feedback.

## 0.11.0（草案・未公開）

- 「中古販売」に「出品説明と見比べる（手入力）」を足しました。買った PC の説明文にある CPU・メモリ・ドライブを写すと、計測と並べて見られます。出品者からファイルをもらっていなくても使えます。
- 「一致」「差あり」を自動で出すのは、搭載量が分かったメモリだけです。ほかは並べて出すので、目で確かめてください。入力した内容は保存しません。

English (draft, not released): the Resale page can now show what a listing says (CPU, memory and drive, typed by you) next to the measurement, without a file from the seller. Only memory whose installed size is known is marked as the same or different. What you type is not saved.

## 0.10.1（草案・未公開）

PC ミエルのプログラムに、コード署名を付けました。機能は 0.10.0 と同じです。

- 配った後に書き換えられていないことを、Windows が確かめられます。ファイルのプロパティの「デジタル署名」でも見られます。
- Windows の SmartScreen の警告は、署名があってもしばらく出ることがあります。
- 0.10.0 から、いつもの更新で入ります。Windows の「ルート証明書の自動更新」を切っている PC では、更新が断られることがあります。その時は、zip をダウンロードして入れ替えてください。

English (draft, not released): the programs of PC Mieru are now code-signed, so Windows can check that they were not changed after release. Features are the same as in 0.10.0. SmartScreen may still show a warning for a while. The update from 0.10.0 works as usual; on a PC where the automatic update of root certificates is turned off it may be refused, and then please download the zip and replace the folder.

## 0.10.0

中古の PC を売る人・買った人のための機能と、自分の PC の記録（PC カルテ）を足しました。計測結果や記録をインターネットへ送ることはありません。

**中古販売（新しいページ・`pcmi resale`）**

- この PC を計測して、中古で売る時の説明文の下書きを作ります。詳しい版と、1000 文字以内の短い版があり、10 言語で出せます。
- 購入時期・傷・付属品など、売る人しか知らないことは、記入欄に書きます。書いた内容はこの PC に保存します。
- 読めなかった値は「測れず」と出します。「無い」や 0 とは書きません。良し悪しの判定・診断・保証はしません。
- シリアル番号・PC 名・ユーザー名を書く欄は、計測結果の形式にありません。

**届いた PC を見比べる（`pcmi resale --compare`）**

- 売り手が PC ミエルで作った計測結果（.json）と、届いた PC を 1 行ずつ比べます。違う所が先に出ます。
- シリアル番号を含まないので、同じ 1 台であることの証明にはなりません。

**PC カルテ（点検ページの「カルテ」タブ・`pcmi karte`）**

- ドライブの書き込み量・使用時間・消耗、温度、GPU のファンを記録して、月ごとの変化を見られます。寿命の予測や診断はしません。
- 開いた日に 1 回だけ自動で記録する設定があります。初めは切ってあります。
- 記録はこの PC の `%LOCALAPPDATA%\PCMieru\karte` に置きます。

**直した所**

- 暗い画面で、押せないチェック欄と選択欄の文字がほとんど読めなかったのを直しました。文字の欄・一覧・ページのスクロールバーも暗い色になります。
- 終わりかけのプロセスを終了しようとした時に「権限がない」と出ることがあったのを直しました。終わったことを伝えます。`pcmi kill` も同じです。

**まだ使えない所・確かめていないこと**

- 中古販売のページにある「USB の結果を開く」と「USB で起動した PC とつなぐ」は、USB から起動する版で使うボタンです。USB 版はまだ配布していません。本物の PC での確認が済んでから出します。
- 止まっているハードディスクが、PC カルテの自動の記録で回り出さないかは、本物のハードディスクで確かめていません。
- 記憶域プール（複数のドライブをまとめる Windows の機能）のある本物の PC では確かめていません。
- 足した文の訳は AI が作りました。その言語を母語とする人による確認はしていません。
- 一覧を出した直後に終わったプロセスが「保護」と出ることがあります。害はありません。

English: 0.10.0 adds a "Resale summary" page (`pcmi resale`) that measures this PC and drafts a listing text in 10 languages, a line-by-line comparison of a PC that arrived with the seller's file (`pcmi resale --compare`), and a log of your own PC month by month (`pcmi karte`; automatic recording is off by default). Measurements and records are never sent to the internet. Values that could not be read are shown as not measured, and nothing is graded, diagnosed or guaranteed. It also fixes unreadable disabled check boxes and drop-downs in the dark theme, and "no permission" shown for a process that was already closing. The two USB buttons on the new page need the USB edition, which is not released yet. Not checked: whether automatic recording leaves a sleeping hard disk asleep, a real PC with Storage Spaces, and the new translations, which were made by AI.

## 0.9.2

- Windows のタスク マネージャーを PC ミエルに置き換えるバッチと、元に戻すバッチ（`PCMieru-Replace-TaskManager.cmd`・`PCMieru-Restore-TaskManager.cmd`）を zip に入れました。これまではリポジトリから取る必要がありました。実行しなければ何も変わりません。使い方は `docs/TASKMGR.md` にあります。
- 0.7.3 以前の版は、この版へ自動では更新できません（.cmd の入った zip を受け取らない作りのためです）。zip をダウンロードして、新しいフォルダに展開してください。0.7.4 以降は今までどおり更新できます。

English: 0.9.2 puts the two batches that replace and restore Windows Task Manager in the zip; nothing changes unless you run them (see `docs/TASKMGR.md`). Versions 0.7.3 and older cannot update to this version by themselves, because their updater refuses a zip with a .cmd file: download the zip and unzip it into a new folder. 0.7.4 and newer update as before.

## 0.9.1

0.9.0 の小さな直しです。

**画面の収まり**

- ドイツ語で、プロセス一覧に初めの大きさで横スクロールが出ていたのを直しました（名前の列の初期幅を 190 から 170 にしました）。
- ロシア語で、小さい窓のときに、プロセスの詳細欄と概要の並べ替えの見出しで、単語が途中で折り返されていたのを直しました。翻訳文は変えていません。

**操作で作れてしまう食い違いの直し**

- パーツぐらし（Party）の拡大率の吸着が 0.8〜6.0 の外に出ないようにしました。
- 設定ファイルの真偽の値が読めない文字のとき、既定の値に戻るようにしました。上げる操作でないときに、上げる確認が出ないようにしました。
- 論理 CPU ごとの表示の切り替えは、最初の値が届くまで、外して押せない状態で出すようにしました。保存した選択は変えません。
- GPU の一覧を読めなかったときは「無い」と扱わず「不明」と扱うようにしました。カードの番号は、答えが届いた時点でどのカードも使っていない場合にだけ外します。

**確かめたことと限界**

- 全テストプロジェクトの試験と、全 10 言語で、100% の表示倍率でプロセス一覧が横スクロールなしで収まることを確かめる試験を通しました。ロシア語は 100% と 150%、小さい窓でも確かめました。
- 小さい窓のプロセス一覧で、検索欄が隣の表示欄と重なる箇所は残っています（0.9.0 からあり、この版では直していません）。

English: 0.9.1 fixes the German process list needing a horizontal scrollbar at 100%, Russian words split mid-word in the process detail pane and the overview ranking header at the smallest window, and several states the UI could get into (Party zoom snap outside 0.8–6.0, unreadable boolean settings, a raise confirmation for a non-raise, the per-CPU box before the first sample, an unreadable GPU list treated as "none").

## 0.9.0

0.8.8 までの変更を含みます。この版で、日本語と英語のほかに、8 つの言語の訳が入ります。

**新しい言語**

- 簡体字中国語（zh-Hans）、繁体字中国語（zh-Hant）、韓国語（ko）、スペイン語（es）、ポルトガル語（ブラジル、pt-BR）、ドイツ語（de）、フランス語（fr）、ロシア語（ru）が加わり、日本語・英語と合わせて 10 言語になりました。
- **訳は AI が作りました。誤りが含まれていることがあります。** その言語を母語とする人による確認はしていません。画面の文字が長くて切れる箇所が残っている場合もあります。
- 言語は設定ページで選べます。コマンド（`pcmi`）は `--lang` で指定します。

**言語の初期値と、すでに設定している人**

- 言語をまだ選んでいないとき、初期値は OS の表示言語で決まります。対応は次のとおりです。`ja-*` は日本語、`ko-*` は韓国語、`es-*` はスペイン語、`de-*` はドイツ語、`fr-*` はフランス語、`ru-*` はロシア語、`pt-*` はすべてポルトガル語（ブラジル）、中国語は、`zh-TW`・`zh-HK`・`zh-MO`・繁体字（`zh-Hant`、`zh-CHT`）は繁体字中国語、それ以外の `zh`（地域の無い `zh`、`zh-CN`・`zh-SG`・`zh-MY` などの `zh-*`、簡体字の `zh-Hans`・`zh-CHS`）は簡体字中国語です。文字の種類（`Hans`・`Hant`・`CHS`・`CHT`）が地域より先に効くので、`zh-Hans-HK` は簡体字です。中国語以外で上に無い言語の OS は英語です。
- **すでに言語が保存されている人は、その言語のままです。** 0.8 系は、設定を変えたときと、画面を閉じるたびに、`gui.ini` へ `language=` を書きます。そのため、ドイツ語などの OS で 0.8 系を一度でも起動して閉じた人は、0.9.0 に更新しても英語のままです。OS の言語に変えるには、設定ページで言語を選んでください。以前の版を一度も使ったことがない人（`gui.ini` が無い人）だけが、OS の言語が初期値になります。これまでに公開したどの版も `language=` を書くので（v0.1.0 のタグでも確かめました）、0.8 系より前の版を使って閉じた人も、保存された言語のままです。
- `pcmi`（コマンドと MCP）は、画面の設定ファイルを読みません。`--lang` が無ければ OS の言語で決まるので、画面の言語と `pcmi` の言語が違うことがあります。ただし、`get_windows_admin_guidance` の `language` は除きます（省略したときの既定は `ja` で、OS の言語は見ません。下の MCP の項）。

**MCP の `language`（`get_windows_admin_guidance`）**

AI から PC ミエルを操作する人（MCP を使う人）に関わる変更です。変わるのは `get_windows_admin_guidance` の `language` だけです。

- **受け付ける値が増えます。** これまでは `ja` と `en` だけでした。0.9.0 では、画面と同じ 10 個のタグ（`ja`・`en`・`zh-Hans`・`zh-Hant`・`ko`・`es`・`pt-BR`・`de`・`fr`・`ru`）を受け付けます。これまで `de` などは「'de' is not available yet」と断られていました。0.9.0 では断られません。ツールの入力の定義（`enum`）に並ぶのは、この 10 個の正確なタグだけです。サーバー側は、値の前後の空白と大文字小文字を区別せず、`pt_br` の書き方も `pt-BR` と読みます（`enum` を先に検査する MCP クライアントは、そうした書き方をサーバーに届く前に断ることがあります）。省略したときの既定は、これまでどおり `ja` です（OS の言語は見ません）。
- **返る案内文は日本語と英語の 2 種類だけです。** `ja` には日本語、それ以外の 9 個のタグには、`en` と同じ英語の案内文が返ります。この案内文は、管理者が自分の手で実行するための固定の案内（コマンドと注意書き）で、新しい言語への訳は入れていません。`language: "de"` と書いても、ドイツ語にはなりません。
- **受け付けない値の断り文が変わります。** 知らない語と `qps` は、「language must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru」と断られます（これまでは「language must be ja or en」）。断るときに、入力された文字は書き戻しません。
- **ツールの入力の説明文（`description`）を、実際の挙動に合わせて直しました。** これまでの「Language for the instructions. Default Japanese (ja); en for English.」は、受け付ける値・省略したとき・受け付けない値のときを言っていませんでした。いまの文は次のとおりです（英語のままです）: 「Language tag of the guidance text; one of the listed values (surrounding spaces and letter case are ignored, pt_br is read as pt-BR). Default ja when omitted; the OS language is not used. The guidance text exists in Japanese and English only: ja returns Japanese, and every other listed tag returns the same English text as en. A value that is not listed is refused.」。
- 変わらないこと: 案内文の中身（コマンド、注意書き）、`category` の値、返す JSON の形（`pcm-win-admin-guidance/1`）。

**確かめたことと、確かめていないこと・限界**

- 確かめたこと: 画面の自動の通し確認（日本語・英語と同じ約 2000 項目。文字が枠からはみ出していないかを含む）を、新しい 8 言語のすべてで 100% の表示倍率で、ドイツ語・ロシア語・フランス語・スペイン語・韓国語は 150% でも通しました。通し確認で見つかった、切れる文字（ドイツ語の「Arbeitsspeicher」の見出し、フランス語の「Par mémoire」のボタン、フランス語・ロシア語の更新の選択欄、韓国語の PC 構成の左の木、画面下の更新のお知らせ）と、PC 構成ページの項目名・`pcmi` の項目名が新しい言語で英語のままだった不具合は、この版で直しました。各言語で画面写しを目で見て確かめた画面は一部です。
- 訳は AI が作ったもので、母語とする人による確認はしていません。今回足した「差分だけの更新」にあたる語は、言語ごとに私たちが決めたもので、繁体字中国語の「增量更新」は台湾の用語と違う可能性があります。
- ロシア語では、設定ページの長い説明文が、単語の途中で折り返されることがあります（日本語の Windows で確かめた見た目で、ロシア語の Windows でも起きるかは確かめていません）。
- 実際のロケールで目で見る確認が、まだ残っています: 簡体字中国語の CPUID の表記、韓国語の「보통 초과」「보통 미만」、フランス語の「Mode efficacité」、スペイン語の長い表示。
- 擬似ロケール（`qps`）は開発用です。初期値にはならず、選択肢の一覧にも入りません。ただし、`--lang qps` で通常に起動して閉じると `gui.ini` に残り（開発用の `--smoke` などの起動は書きません）、次の起動以降も、設定ページで別の言語を選び直すまで続きます（そのあいだ、選択欄にタグが表示用に 1 つ足されます）。
- 日本語と英語しかなく、新しい言語では英語（または日本語）になる物: パーツぐらしの窓、`get_windows_admin_guidance` の案内文、`pcmi` の一部の表示（`proc` など）、よく知られたプロセスの説明文、更新を断ったときの理由の一部。
- 実際の PC の画面で全部の言語を見たわけではありません。

### English

Includes the changes up to 0.8.8. Besides Japanese and English, this version adds eight translations.

**New languages**

- Simplified Chinese (zh-Hans), Traditional Chinese (zh-Hant), Korean (ko), Spanish (es), Portuguese (Brazil, pt-BR), German (de), French (fr) and Russian (ru) join Japanese and English, ten languages in all.
- **The translations were made by AI and may contain mistakes.** They have not been checked by native speakers. Some text may still be cut off where it is longer than the space it was given.
- The language is chosen on the Settings page. The `pcmi` command takes `--lang`.

**The default language, and people who have already set one**

- When no language has been chosen, the default follows the display language of Windows: `ja-*` Japanese, `ko-*` Korean, `es-*` Spanish, `de-*` German, `fr-*` French, `ru-*` Russian, every `pt-*` Portuguese (Brazil), for Chinese, `zh-TW`, `zh-HK`, `zh-MO` and Traditional (`zh-Hant`, `zh-CHT`) give Traditional Chinese, and every other `zh` (a bare `zh`, `zh-*` such as `zh-CN`, `zh-SG` and `zh-MY`, and the Simplified `zh-Hans` and `zh-CHS`) gives Simplified Chinese. The script wins over the region, so `zh-Hans-HK` is Simplified. Any other, non-Chinese language of Windows gets English.
- **A saved language is kept.** 0.8.x writes `language=` to `gui.ini` whenever a setting changes and every time the window is closed. So a person on a German Windows who has started and closed 0.8.x even once stays on English after updating to 0.9.0. Choose the language on the Settings page to change it. Only a person who never used an earlier version (no `gui.ini`) gets the language of Windows as the default. Every version published so far writes `language=` (checked on the v0.1.0 tag too), so someone who used and closed a version older than 0.8 keeps the saved language as well.
- `pcmi` (the command and MCP) does not read the settings file of the app. Without `--lang` it follows the language of Windows, so the app and `pcmi` can show different languages. The exception is the `language` argument of `get_windows_admin_guidance`: when left out it is `ja` and the language of Windows is not looked at (see the MCP section below).

**MCP `language` (`get_windows_admin_guidance`)**

This concerns people who drive PC Mieru from an AI over MCP. Only the `language` argument of `get_windows_admin_guidance` changes.

- **More values are accepted.** Until now only `ja` and `en` were accepted. In 0.9.0 it accepts the same ten tags as the app (`ja`, `en`, `zh-Hans`, `zh-Hant`, `ko`, `es`, `pt-BR`, `de`, `fr`, `ru`). Until now `de` and the others were refused with "'de' is not available yet"; in 0.9.0 they are not refused. The input definition (`enum`) lists exactly those ten tags, nothing else. The server itself ignores surrounding spaces and letter case and reads `pt_br` as `pt-BR` (an MCP client that checks the `enum` first may refuse such spellings before they reach the server). When the argument is left out, the default is still `ja` (the language of Windows is not looked at).
- **The guidance text returned exists in two languages only.** `ja` gets Japanese; each of the other nine tags gets the same English text as `en`. This guidance is a fixed set of commands and notes that an administrator runs by hand, and it has not been translated into the new languages. `language: "de"` does not give German.
- **The refusal text for an unaccepted value changes.** An unknown word and `qps` are refused with "language must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru" (it used to be "language must be ja or en"). The refusal never repeats what was typed.
- **The description of the input (`description`) is corrected to match the actual behaviour.** The previous "Language for the instructions. Default Japanese (ja); en for English." did not say which values are accepted, what happens when the argument is left out, or what happens to a value that is not accepted. The text now is (English): "Language tag of the guidance text; one of the listed values (surrounding spaces and letter case are ignored, pt_br is read as pt-BR). Default ja when omitted; the OS language is not used. The guidance text exists in Japanese and English only: ja returns Japanese, and every other listed tag returns the same English text as en. A value that is not listed is refused."
- Unchanged: the content of the guidance (commands and notes), the values of `category`, and the shape of the returned JSON (`pcm-win-admin-guidance/1`).

**What was checked, what was not, and limits**

- Checked: the automated walk through the screens (the same ~2000 items as for Japanese and English, including whether any text sticks out of its box) passes in all eight new languages at 100% display scale, and in German, Russian, French, Spanish and Korean at 150% too. What the walk found is fixed in this version: text that was cut off (the German "Arbeitsspeicher" header, the French "Par mémoire" button, the French and Russian update-mode box, the Korean tree of the PC specs page, the update notice at the bottom of the window), and the item names of the PC specs page and of `pcmi` that were still English in the new languages. Screenshots were looked at by eye for some screens in each language, not all.
- The translations were made by AI and have not been checked by native speakers. The term added last for "changes-only update" was chosen by us for each language; the Traditional Chinese "增量更新" may differ from the wording used in Taiwan.
- In Russian, long explanatory paragraphs on the Settings page may wrap in the middle of a word (seen on a Japanese-language Windows; not checked on a Russian Windows).
- Checks in the real locales are still open: the CPUID wording in Simplified Chinese, "보통 초과" and "보통 미만" in Korean, "Mode efficacité" in French, and long labels in Spanish.
- The pseudo-locale (`qps`) is for development. It is never the default and never offered as a choice. But a normal start with `--lang qps`, once closed, leaves it in `gui.ini` (the development-only `--smoke` and similar starts write nothing), so it stays on in later starts until another language is chosen on the Settings page (meanwhile the box shows its tag as one extra display entry).
- Exist in Japanese and English only, so they show English (or Japanese) in the new languages: the Parts Life window, the guidance text of `get_windows_admin_guidance`, some `pcmi` output (such as `proc`), the descriptions of well-known processes, and part of the reasons given when an update is refused.
- Not every language was looked at on a real PC screen.

## 0.8.8

0.8.7 の変更を含みます。**この版で変えたのは、設定ページの開き方だけです。**新しい言語はありません。見た目と操作は同じです。

- 設定ページが、段階的に組み変わりながらゆっくり開く問題を直しました。ページの表を、文字や項目を 1 つ変えるたびに全部組み直していたのが原因です（開くまでに 278 回）。まとめて設定して 1 回だけ組む形にしました（39 回）。
- 左のメニューの「設定」にマウスを少し置くと、クリックの前にページを先に作ります。起動したときには何も作らないので、置かない限り使うメモリは変わりません。
- 開く時間（試験用の仮の環境で測定）: 1.6〜2.0 秒から 0.6〜0.8 秒へ。「設定」にマウスを置いてからクリックした場合は約 0.27 秒です。先に作る分の費用は、メモリで 0〜2.5 MB、CPU で約 0.55 秒を 1 回だけです。
- 限り: 目標にした約 0.15 秒には届いていません。実際のオーナーの PC での体感は確認していません。ComboBox や入れ子のパネルを減らす見直しはしていません。署名はありません。

### English

This release contains 0.8.7. **The only change is how the settings page opens.** No new language; what you see and do is the same.

- Fixed the settings page opening slowly and in visible steps. Its table was laid out again from scratch each time a text or an item changed (278 times per open); the settings are now applied together and laid out once (39 times).
- Resting the pointer on "Settings" in the left menu builds the page before the click. Nothing is built at start-up, so memory does not change unless the pointer rests there.
- Open time (measured on a test setup with fake data): 1.6-2.0 s before, 0.6-0.8 s now; about 0.27 s when the pointer rested on "Settings" before the click. The cost of building ahead is 0-2.5 MB of memory and about 0.55 s of CPU, once.
- Limits: the target of about 0.15 s is not reached. Not checked on the owner's own PC. Fewer ComboBoxes / nested panels was not done. Not code-signed.

## 0.8.7

0.8.6 の変更を含みます。**この版のプログラムは 0.8.6 と同じで、変えたのは配り方だけです。リリースのページに、差分（変わったファイルだけの zip と、その内容を書いた `app.json`）を一緒に付けます。**新しい言語はありません。見た目と操作は同じです。

- 0.8.6 以降のアプリは、この版へ更新するとき、まず差分で準備します。差分の SHA-256 や中身が合わない、組み立てた結果が全体の zip と違う、などのときは、これまでと同じ全体の zip で準備します。全体の zip は全ての版で配ります。
- 実機の確認: 公開されている本物の 0.8.6 から CI で作った 0.8.7 へ、差分（21 ファイル・約 11.5 MB）で準備して入れ替え・起動まで通る試験（3 本）と、差分を 1 バイト壊すと全体の zip に切り替わり壊れた差分を覚えて二度と求めない試験が通っています。`app.json` の `manifestSha256` は、この版の `manifest.json` の SHA-256 と一致しています。
- 限り: 実際のオーナーの PC での確認はしていません。署名はありません。0.8.5 以前のアプリは差分を使わず、これまでどおり全体の zip で更新します。

### English

This release contains 0.8.6. **The program is the same as 0.8.6; only the way it is published changes: the release page now also carries the delta (a zip of only the changed files, and an `app.json` that describes it).** No new language; what you see and do is the same.

- An app of 0.8.6 or later stages this update from the delta first. If a hash or content does not match, or the composed folder differs from the full zip, it is staged from the full zip as before. The full zip is published for every version.
- Checked on a real pair: from the real published 0.8.6 to a CI build of 0.8.7 (21 files, about 11.5 MB) the delta trials pass: stage, swap, verify and start; and a delta with one byte changed falls back to the full zip, is remembered as bad and is not asked for again. The `manifestSha256` of `app.json` equals the SHA-256 of this release's `manifest.json`.
- Limits: not checked on the owner's own PC. Not code-signed. An app of 0.8.5 or earlier does not use the delta and updates from the full zip as before.

## 0.8.6

0.8.5 の変更を含みます。**この版で変えたのは 1 つだけです。更新する側の「差分で準備する」switch を入れました**（`UpdateService.DeltaEnabledByDefault` を `true` に）。新しい言語はありません。見た目と操作は 0.8.5 と同じです。

- 入れたあとの動き: この版（0.8.6）が次の版へ更新するとき、リリースのページに差分（変わったファイルだけの zip）があれば、まず差分で準備します。差分が無い版、差分の SHA-256 や中身が合わない、組み立てた結果が全体の zip と違う、などのときは、これまでと同じ全体の zip で準備します。全体の zip は全ての版で配ります。
- 実機の確認: 本物の v0.8.4 の配布物から CI で作った 0.8.5 へ、差分（21 ファイル・約 11.5 MB）で準備して入れ替え・起動まで通る試験（3 本）が通っています。差分を 1 バイト壊すと、全体の zip に切り替わり、壊れた差分を覚えて二度と求めない試験も通っています。
- 切る方法: 次の版で `DeltaEnabledByDefault` を `false` に戻せば、全体の zip だけの動きに戻ります。
- 限り: この版のリリースのページには、差分は付きません。署名はありません。

### English

This release contains 0.8.5. **The only change: the switch that lets the updater stage from a delta is on** (`UpdateService.DeltaEnabledByDefault` is `true`). No new language; what you see and do is the same as 0.8.5.

- Behaviour: when 0.8.6 updates to a later version and that release page carries a delta (a zip of only the changed files), the update is staged from the delta first. If a release has no delta, or a hash or content does not match, or the composed folder differs from the full zip, it is staged from the full zip as before. The full zip is published for every version.
- Checked on a real pair: the three delta trials pass from the real v0.8.4 files to a CI build of 0.8.5 (21 files, about 11.5 MB): stage, swap, verify and start. A delta with one byte changed falls back to the full zip, is remembered as bad and is not asked for again.
- Turning it off: set `DeltaEnabledByDefault` back to `false` in the next release and an update uses only the full zip again.
- Limits: this release page carries no delta. Not code-signed.

## 0.8.5

0.8.4 の変更を含みます。**この版に新しい言語は入っていません**（日本語と英語のままです）。**更新の差分配信（delta。変わったファイルだけを配る仕組み）は入っていますが、既定で無効です。この版では配りません。** 利用者に見える変更は小さく、多くは更新・検査・保存まわりの「失敗したときの扱い」を直したものです。

**差分配信（delta）について**

- 配る側（`tools/publish.ps1`、CI、リリースの手順、確認用の `BundleCheck`）と、更新する側（差分の選び方・ダウンロード・手元での組み立て・検証・全体への切り替え）の仕組みを入れました。
- 更新する側の差分の switch は **既定で切れています**（`UpdateService.DeltaEnabledByDefault = false`）。切れている間は、これまでと同じ全体の zip だけで更新します。状態ファイル（`state.json`）に足した新しい項目にも触りません。
- リリースの手順の既定は「report」で、差分を作って確認するところまでです。リリースのページには付けません。そのため、この版の更新で差分が使われることはありません。
- 設定ページの更新の節に、「前回の準備」という行を足しました。差分で準備したとき、または差分の switch が入っていたのに全体で準備したときだけ出ます。この版の既定では、出ません。
- 壊れていると分かった差分は、版（タグ）と差分 zip の SHA-256 で覚えます（`DeltaBrokenTag`・`DeltaBrokenSha`）。同じ差分を何度も取り直さないためです。全体の zip には影響しません。この記録は、全体の準備が途中で例外を出しても消えないよう、壊れていると分かった時点で書きます。switch が切れている間は使いません。

**変えたこと（利用者に見えるもの）**

- 設定の About（バージョンの行）の下に、控えめな「開発を支援する（Ko-fi）」ボタンを足しました。押したときだけ、既定のブラウザーで Ko-fi のページを開きます。アプリからは何も送りません。起動時には何も開きません。
- 最小のウィンドウで「パフォーマンス」の CPU のページを開くと、グラフの高さが 0 になり、見出しに重なる不具合を直しました。CPU の「いま」の欄が、グラフの最小の高さを残して譲ります。
- 概要の一覧で、1 行が 256 px 以上になると、画面部品が行の高さを 1 バイトでしか持てないため、行が 256 で割った余りの高さで描かれて欠ける不具合と、長いリンクが端で切れる不具合を直しました。収まらない分は削り、リンクは折り返します。
- GPU の詳細で、遮断器（応答しない GPU の詳細を、次の起動まで読まないようにする仕組み）が切った GPU は、「エラー」ではなく「非対応（Unsupported）」と答えます。アプリが選んで読んでいない状態で、いま壊れているわけではないためです。MCP の詳細では `unsupported` / `detailDisabled` になります。また、SensorHost が「この GPU の読み取りが止まった」と報告してから終わったときは、止まった側の GPU を切ります（これまでは、そのとき購読していた GPU を切ることがありました）。
- メモリの検査の途中で、Windows が空きメモリの量を答えなくなったときは、検査を止めて「空きメモリの量を確認できなくなったため、途中で自動的に止めました」と注記します。メモリの不具合の指摘ではありません。
- 保存が新しい版で作られていたとき（パーツぐらし機能の保存の `SaveVersion` が、この版の知っているものより新しいとき）は、読むだけで書き戻さなくなりました。書き戻すと、新しい版にしかない形が平らに戻るためです。引き継ぎの確認でも「新しい版で作られています。そのまま残してあります」と言います。
- 設定の、ログオン時にパーツぐらしを起動する欄が、確認の途中で例外が出ると灰色のまま戻らなくなることがあるのを直しました。例外のあとも、いまの状態を読み直して見せ、押せる状態に戻します。
- 設定の言語欄に、`--lang qps`（試験用の言語）で起動したとき、「English」と偽らず、その言語のタグを出すようにしました。

**変えたこと（更新の失敗の扱い）**

- 更新の状態ファイル `state.json` が、ほかのプログラムに開かれているなどで「今は読めない」とき、壊れたものとして新しい状態で上書きすることをやめました。何も書かず、何も消さず、次の機会に読み直します。壊れている・無い場合の動きは変えていません。
- 準備（stage）のフォルダーを消す前に、`state.json` から「準備した」の記録を先に外すようにしました。記録を書けなかったときは、フォルダーも消しません。取り下げられた版のフォルダーは、記録が書けなくても消します。これまでは、途中で失敗すると、記録だけがなくなったフォルダーを指すことがありました。
- ダウンロードした zip を、この PC が読めなかったとき、または署名の確認がこの PC の都合（ウイルス対策ソフトがファイルを持っている、メモリ不足、失効の確認ができない、など）で終わらなかったときは、その版を永久に拒否した記録にはしないようにしました。次の確認でもう一度試します。zip の中身の壊れや、署名そのものの不正は、これまでどおり記録して拒否します。

**見えない変更（動作の裏側・点検・試験）**

- 更新・検査・保存・MCP・計測の各部分を点検して直した分があります。例: 検査の停止で、基準の記録のロック待ち（最大 15 秒）が中断できる／GPU 検査の停止で、読み取り中のものを待ってから止める／システム情報で、署名済みドライバが多い PC を「読み切れなかった」としない／イベントログの待ちが 250 ms 何も来なくても、全体の期限までは待つ／MCP で、実行中の id と同じ id の呼び出しをすぐ断る・45 秒で打ち切った道具の後始末／ネットワーク計測の ETW の後始末と、接続してすぐ閉じる相手がいたときの待ち直し／SensorHost の GPU の取得で、2 つのスレッドが触る状態を保護（AMD の ADLX は一度に 1 本ずつ読む）／パーティの保存の期限の数え方を、壁時計から単調な時計へ。
- 失敗の文に書く秒数を、PC の地域設定によらず小数点（`1.5 s`）で書くようにしました。
- 文書（`SPEC`・`MCP`・`REDACTION` など）を、実際の動作に合わせて直しました。コメントと試験の例にあった実名を、架空の名前に置き換えました。リポジトリに不要なファイルや、個人のパスが入っていないかを見る検査（`tools/check-repo-hygiene.ps1`）を足しました。
- 翻訳の道具（`tools/i18n-export`）の、書き出し先の確認や、見えない文字の扱いなどを直しました。アプリの言語は増えていません。
- 試験を多く足し、時間や環境に左右されやすい試験を直しました。

**確かめていないこと・限界**

- **差分配信は、この版では使われません。** 実際に配る・利用者の PC で差分から更新する、という流れは、この版では起きません。実機で確かめたのは、この PC の隔離した場所での試験 3 本（合格）だけです。利用者の PC・GitHub の実際の配信を通した確認は、していません。
- **実機（実際の PC の画面）での目視確認はしていません。** 例外は、上の差分配信の隔離した場所での試験と、最小ウィンドウの CPU ページの修正の局所の試験です。そのほかは、自動の試験で確かめています。Ko-fi のボタンの見え方、DPI や文字サイズを変えた PC での見え方は、見ていません。
- 概要の一覧の、高すぎる行の修正は、長い文のときに文を削る（見出しを残して本文を落とす）作りです。どのくらいの長さから削られるかは、測っていません。
- GPU の遮断器・メモリ検査・保存の扱いなどの直しは、自動の試験で確かめたものです。実際の GPU が応答しなくなる場面や、実際に空きメモリが読めなくなる場面は、再現していません。
- 0.8.3 の PC で起動できなかった原因は、この版でも分かっていません（0.8.4 の記載のままです）。
- この版の配布物には、署名が付いていません。
- 伏せ字・言語の下準備の限りは、0.8.0 の記載のままです。

### English

Includes the changes of 0.8.4. **No new language ships in this version** (Japanese and English only). **The changes-only update (delta: shipping only the files that changed) is in the code but switched off by default, and this version does not ship one.** The changes you can see are small; most of this version fixes how updates, checks and saves behave when something fails.

**About the changes-only update (delta)**

- The publishing side (`tools/publish.ps1`, CI, the release steps and the `BundleCheck` tool) and the updating side (choosing a delta, downloading it, composing the new folder from the installed one, verifying it, and falling back to the full package) are in.
- The switch on the updating side is **off by default** (`UpdateService.DeltaEnabledByDefault = false`). While it is off, an update uses only the full zip, as before, and the new fields added to `state.json` are not touched.
- The default mode of the release steps is "report": the delta is built and checked, and not attached to the release page. So no update in this version uses a delta.
- The "Last prepared update" row in the Updates section of the settings is new. It is shown only when the last update was prepared from a delta, or prepared from the full package although the delta switch was on. With the default of this version it does not appear.
- A delta that is found to be bad is remembered by the version (tag) and the SHA-256 of the delta zip (`DeltaBrokenTag`, `DeltaBrokenSha`), so the same delta is not downloaded again. The full zip is not affected. The record is written as soon as the delta is found bad, so it is not lost if the preparation of the full package then ends with an exception. It is not used while the switch is off.

**What changed (visible)**

- A quiet "Support development (Ko-fi)" button was added under the version line in the settings. It opens the Ko-fi page in the default browser only when pressed. The app sends nothing and opens nothing at start.
- In the smallest window, the CPU page of "Performance" no longer shrinks its graph area to height 0 and overlaps the header. The live CPU panel now gives way and leaves the graph its minimum height.
- In the Overview list, a row that grew too tall (a list box keeps a row height in one byte, so a row of 256 px or more came out as the height modulo 256) was drawn cut off, and a long link was cut at the edge. What does not fit is now cut, and the link wraps.
- In the GPU detail, a GPU whose detail the breaker switched off (the breaker stops reading a GPU that does not answer, until restart) now answers "unsupported" instead of "error": it is a state the app chose, not something failing now. The MCP detail says `unsupported` / `detailDisabled`. When SensorHost reports that the read of one GPU hung and then ends, the breaker switches off that GPU (before, it could switch off the one subscribed at that moment).
- When Windows stops saying how much memory is free during the memory check, the check stops and notes "Stopped early automatically because the amount of free memory could no longer be read". It is not a finding about the memory.
- A Parts Life save made by a newer version (its `SaveVersion` is newer than this version knows) is read but no longer written back, because writing it back would flatten what only the newer version understands. The import check also says that the new save was made by a newer version and was left as it is.
- The sign-in (startup) box in the settings could stay grey when an exception came during its check. It now reads the current state again, shows it, and becomes usable again.
- The language box in the settings now shows the tag of the language in use when the app was started with `--lang qps` (a test language), instead of showing "English".

**What changed (how a failed update is handled)**

- When `state.json` of the update cannot be read right now (another program holds it, and so on), it is no longer replaced by a fresh state as if it were corrupt. Nothing is written or cleared, and it is read again next time. A missing or corrupt file behaves as before.
- Before the folder of a prepared update is cleared, the "prepared" record is first taken out of `state.json`. When the record cannot be written, the folder is not cleared (the folder of a withdrawn release is cleared even then). Before, a failure in between could leave a record naming a folder that was gone.
- When the downloaded zip cannot be read on this PC, or the signature check cannot finish for a reason of this PC (a virus scanner holds the file, out of memory, revocation cannot be checked, and so on), the release is no longer recorded as refused for good. The next check tries again. A zip whose content is broken, and a signature that is itself invalid, are recorded and refused as before.

**Not visible (behind the scenes, review and tests)**

- Several parts of the updates, checks, saves, MCP and the meters were reviewed and fixed. Examples: a stop ends the wait for the baseline record's lock (up to 15 s); the GPU check waits for a read that is in progress before it stops; the system information no longer reports an incomplete read on a PC with many signed drivers; a quiet 250 ms in the event log read is not the end, the deadline of the whole read is; in MCP, a second call under an id that is still running is refused at once, and a tool that was cut off at 45 s is cleaned up; the network meter's ETW cleanup, and its wait that starts again when a client connects and closes at once; the shared state of the SensorHost GPU caches (AMD's ADLX is read by one thread at a time); the deadline of the Party save is counted with a monotonic clock instead of the wall clock.
- The seconds written in failure sentences always use a decimal point (`1.5 s`), whatever the PC's regional setting.
- The documents (`SPEC`, `MCP`, `REDACTION` and others) were brought in line with the code. A real name in comments and test examples was replaced by a fictional one. A check that looks for stray files and personal paths in the repository (`tools/check-repo-hygiene.ps1`) was added.
- The translation tool (`tools/i18n-export`) got fixes (checks on where an export is written, handling of invisible characters, and so on). The app has no new language.
- Many tests were added, and tests that depended on time or on the machine were fixed.

**What was not checked, and limits**

- **The changes-only update is not used in this version.** Shipping one, and updating from one on a user's PC, does not happen in this version. What was checked on a real machine is only 3 tests in an isolated place on the development PC (all passed). No check was made on a user's PC or through a real GitHub download.
- **No check was made by eye on a real PC screen.** The exceptions are the isolated tests of the changes-only update above and a local test of the smallest-window CPU page fix. Everything else was checked with automated tests. How the Ko-fi button looks, and how things look on a PC with another DPI or text size, was not looked at.
- The fix for too-tall rows in the Overview list cuts text when a row is too long (the headline stays and the body goes). From what length text is cut was not measured.
- The fixes for the GPU breaker, the memory check, the saves and similar were checked with automated tests. The situations of a real GPU that stops answering, or of free memory that really becomes unreadable, were not reproduced.
- The cause of the 0.8.3 failure to start on one PC is still unknown in this version (as stated in 0.8.4).
- The files of this version are not signed.
- The limits of redaction and of the language groundwork are as written for 0.8.0.


## 0.8.4

0.8.3 の変更を含みます。**この版に新しい言語は入っていません**（日本語と英語のままです）。更新の「新しい版が起動できたかの確認」と、更新の状態の文を直した版です。

**0.8.3 は、ある PC で起動できず、自動で 0.8.2 に戻りました。これは仕組みの設計どおりの動きです。**

- 0.8.3 への更新で、入れ替えのあと新しい版を 3 回起動しようとしましたが、確認が取れませんでした。更新の仕組みは、自動で 0.8.2 に戻し、0.8.3 をその PC では使わない印を付けました。0.8.2 は正常に動いています。戻す動きも印も、設計どおりです。
- その PC の 0.8.3 の印は、外していません。0.8.4 は新しい版なので、アプリの「更新」ボタンで更新できます。手作業は要りません。
- **起動できなかった原因は、特定できていません。** 配布した 0.8.3 のフォルダーそのものは、手元の PC では確認を通ります。0.8.2 と 0.8.3 の間に、起動に関わる変更もありません。そのため、この版では原因を決めつけず、次に同じことが起きたときに理由が分かるようにしました。

**変えたこと**

- 起動の確認が失敗したとき、3 回それぞれの理由（例:「画面を描く前に終わった（コード N）」「呼びかけに 2 秒以内に答えなかった」「通信路が閉じたが、まだ動いていた」）を記録します。コードは、異常終了の値（0xC0000005 など）なら 16 進で書きます。起動の呼び出し自体が例外で失敗したときも、その種類を記録します。更新の結果の記録に、`1: …; 2: …; 3: …` の形で残ります。
- 起動の確認を繰り返すとき、2 回目の前に 5 秒、3 回目の前に 10 秒待ちます（ウイルス対策ソフトなどが、入れ替えたばかりのファイルを調べている間に、立て続けに失敗するのを避けるためです）。
- 配布する zip を、更新と同じやり方で実際に起動する確認を、CI とリリースの手順に足しました。zip を展開し、画面を描き、呼びかけに答え、終わるまでを見ます。起動できない zip があれば、リリースがそこで止まります。足りないファイルがある複製は通らないこと（対照）も、同じ試験で確かめます。これまでの試験は、ビルドした場所のものを起動していて、配布する zip そのものは起動していませんでした。
- 更新の状態の文を、言葉を選び直して分かりやすくしました。戻した・使わない印を付けた・入れ替えを始めなかった、などの理由ごとに、日本語と英語の試験があります。戻した理由も区別して書きます（起動できなかった場合と、入れ替えたファイルが想定と合わなかった場合では、文が違います。ほかの理由のときは、「うまくいかなかったため戻した」とだけ書きます）。更新のファイルがまだ揃っていない場合は、「入れません」ではなく「いまは入れません」と書きます。「確かめられなかった」は「確認できなかった」に改めました。

**確かめていないこと・限界**

- **0.8.3 が起動できなかった原因は、この版でも分かっていません。** 次に起きたとき、上の記録で理由が分かる状態にしたところまでです。待ち時間の追加で直るかも、確かめていません。
- 待ち時間を足したので、起動できない版を戻すまでの時間が、最大で 15 秒ほど長くなります。
- 実機（実際の PC の画面）での目視確認はしていません。確かめたのは、自動の試験と、画面写しです。

### English

Includes the changes of 0.8.3. **No new language ships in this version** (Japanese and English only). This version changes how the update checks that the new version started, and rewrites the update status texts.

**0.8.3 could not start on one PC and was rolled back to 0.8.2 automatically. This is the mechanism working as designed.**

- During the update to 0.8.3, the new version was started three times after the swap and none of the starts could be confirmed. The update mechanism rolled back to 0.8.2 on its own and marked 0.8.3 as not to be used on that PC. 0.8.2 runs normally. The rollback and the mark are as designed.
- The 0.8.3 mark on that PC has not been cleared. 0.8.4 is a new version, so it can be installed with the "Update" button in the app. No manual steps are needed.
- **The cause of the failed start has not been found.** The shipped 0.8.3 folder itself passes the check on a development PC, and nothing that affects starting changed between 0.8.2 and 0.8.3. So this version does not guess a cause; it makes sure the reason is recorded the next time it happens.

**What changed**

- When the launch check fails, the reason for each of the three attempts is recorded (for example "it ended (code N) before it drew its window", "it did not answer within 2 s" or "the pipe closed while it was still running"). The record of the update result keeps them as `1: …; 2: …; 3: …`. A code that is a crash status is written in hexadecimal (such as 0xC0000005), and when the launch call itself throws, the type of the exception is recorded.
- When the launch check is repeated, it waits 5 s before the second attempt and 10 s before the third (so that a virus scanner or similar that is still looking at freshly swapped files does not make all attempts fail in a row).
- CI and the release now start the shipped zip the way an update starts the new version: unzip, draw the window, answer the pings, end. A zip that cannot start stops the release there. The same test checks that a copy lacking a file does not pass (a negative control). Until now the tests started the build output, not the shipped zip itself.
- The update status texts are reworded in plainer words. Each reason (rolled back, marked as not to be used, swap not started, and so on) has a Japanese and an English test. The reason for a rollback is told apart too: a version that did not start and a version whose installed files did not match what was expected have different sentences, and any other reason says only that the switch did not work. Files of an update that are not all published yet say "cannot be installed yet", not "will not be installed". "could not be verified" is now "could not be confirmed" in the same sense in both languages.

**What was not checked, and limits**

- **The cause of the 0.8.3 failure is still unknown in this version.** It only makes the reason visible the next time. Whether the added waits fix it has not been checked.
- Because of the waits, rolling back a version that cannot start takes up to about 15 s longer.
- No check was made by eye on a real PC screen. What was checked: the automated tests and screenshots.

## 0.8.3

0.8.2 の変更を含みます。**この版に新しい言語は入っていません**（日本語と英語のままです）。設定ページの「更新」の節のボタンの並びの版です。

**「今すぐ確認」と「更新」が、同じ場所で入れ替わっていたのを直しました。**

- 設定ページの「更新」の節のボタンは、左から「今すぐ確認」「更新」「更新内容をブラウザーで開く」の順に、いつも 3 つとも出ます。新しい版が見つかっても、ボタンの位置や幅は動きません（以前は、新しい版が見つかると「更新」が現れて、ほかのボタンが動いていました）。
- 「更新」は、新しい版が見つかるまで灰色です。灰色の間は、ボタンの下に理由が出ます。マウスを重ねても同じ理由が出ます。理由は、まだ確認していない（「「今すぐ確認」で新しい版を探してください」）、新しい版がない（「新しい版はありません」）、確認中、ダウンロード中、ダウンロードした版を確かめている間、入れ替え中、確かめられなかった版、入れ替え先に書き込めない、「更新の確認」の設定が「あとで選ぶ」などで確認しない、のどれかです。
- 「今すぐ確認」は、確認の最中とダウンロード中などを除いて、押せます。ダウンロード中は、ボタンの下に「ダウンロード中です」のように今の段階が出ます。
- Tab キーの順番は、左から「今すぐ確認」「更新」「更新内容」です。
- 試験を足しました。状態を 16 通りほど変えて（日本語・英語）、3 つのボタンがいつも出ていること、互いに重ならないこと、位置と幅が変わらないこと、「更新」が灰色のとき理由の行が空でないことを、単体試験と `--smoke` の両方で見ます。

**確かめていないこと・限界**

- **実機（実際の PC の画面）での目視確認はしていません。** 確かめたのは、サンプルデータで起こした窓の画面写し（日本語・英語、ライト・ダーク、更新の節の各状態）を見たことと、自動試験です。DPI を変えた実機・文字サイズを変えた実機での見え方は見ていません。
- 「更新の確認」が「あとで選ぶ」「確認してから」「オフ」のとき、または GitHub への問い合わせを待っている間は、「今すぐ確認」も灰色のままです（確認しない設定の意図どおりで、変えていません。理由の行は出ます）。
- ボタンの下の理由の文が長いときは、折り返して 2 行になります（画面写しで確認）。ウィンドウの幅が 3 つの列に足りないとき（幅の目安は測っていません。画面写しの幅では 1 本に並び、自動試験の狭い窓では下に回りました）は、3 つ目の「更新内容」が下の段に回ります。この回り方は状態では変わりませんが、理由の行が出たり消えたりすると、下の段の高さは理由の行の分だけ動きます。広いウィンドウでは 3 つとも 1 本の線上に並びます。
- 更新の仕組み（ダウンロード・検証・入れ替え）は変えていません。変えたのは、ボタンの並び・理由の文・Tab の順番だけです。
- 伏せ字・言語の下準備の限りは、0.8.0 の記載のままです。

### English

Includes the changes of 0.8.2. **No new language ships in this version** (Japanese and English only). This version fixes the layout of the buttons in the "Updates" section of the settings.

**"Check now" and "Update" no longer swap places in the same spot.**

- The three buttons in the "Updates" section are always shown, in this order from the left: "Check now", "Update", "Open the update notes in browser". When a newer version is found, no button moves or changes width (before, "Update" appeared at that point and pushed the other buttons).
- "Update" is grey until a newer version is found. While it is grey, the reason is written under the button, and the same reason shows when you hold the mouse over it. The reason is one of: not checked yet ("Press Check now to look for a new version"), no new version ("There is no new version"), a check is running, downloading, checking the download, switching over, a version that could not be verified, the install folder is not writable, or the "Update check" setting is one that does not check, such as "Choose later".
- "Check now" can be pressed except while a check or a download is running. While a download runs, the line under the button names the stage, for example "Downloading now".
- The Tab order is "Check now", "Update", "Notes", left to right.
- Tests added: across about 16 states (Japanese and English) they check that all three buttons are always shown, that they never overlap, that their positions and widths never change, and that the reason line is not empty while "Update" is grey. Both a unit test and `--smoke` check this.

**What was not checked, and limits**

- **No check was made by eye on a real PC screen.** What was checked: screenshots of the window started on sample data (Japanese and English, light and dark, each state of the Updates section) and the automated tests. How it looks on a real machine at other DPI settings or text sizes was not looked at.
- When "Update check" is "Choose later", "Ask first" or "Off", or while a wait for GitHub is in force, "Check now" also stays grey (this is by design, unchanged, and the reason line is shown).
- A long reason text under a button wraps to two lines (seen in the screenshots). When the window is too narrow for the three columns (the exact width was not measured: in the screenshot width they sit on one line, and in the narrow window of the automated test the third went under), the third button, "Open the update notes", goes to a second row. That does not depend on the state, but when a reason line appears or disappears, the height of the second row moves by that line. In a wide window all three sit on one line.
- The update mechanism (download, verification, switching over) is unchanged. Only the button layout, the reason texts and the Tab order changed.
- The limits of redaction and the language preparation stay as written for 0.8.0.

## 0.8.2

0.8.1 の変更を含みます。**この版に新しい言語は入っていません**（日本語と英語のままです）。画面の言葉と操作の整理の版です。

**「更新」という言葉が、アプリの更新と、グラフや数値を読み直すことの 2 つに使われていたのを分けました。**

- ウィンドウの下の帯にあった「更新間隔」の選択欄をなくしました。読み直す間隔は、設定ページの 1 か所だけで選びます（0.5／1／2／5 秒は変わりません）。設定ページの項目名は「表示の更新間隔」にし、下に「グラフや数値を読み直す間隔です」と添えました。
- 下の帯の一時停止ボタンは残しました。文は「表示を一時停止」と「再開」です。止めている間の表示は「表示を一時停止中」、最後に読んだ時刻は「表示 16:44:18」になりました（以前は「更新 16:44:18」）。設定ページの一時停止の項目と、Space キーでの切り替えも、同じ言い方にそろえました。
- 「更新」という言葉は、アプリを新しい版にすることだけに使います（設定ページの「更新」の節、新しい版のお知らせ、更新ページ）。英語も同じ分け方です（Display refresh interval／Pause display／Resume／Shown 16:44:18）。
- 設定ページで、ログオン時の項目への Tab キーの順番を、行の並びに合わせて直しました。
- 試験を足しました。下の帯のほかに間隔を決める操作が無いこと、下の帯の文に「更新」「update」「refresh」の言葉が単独で出ないこと（日本語・英語、動作中・一時停止中）を、`--smoke` と単体試験の両方で見ます。

**確かめていないこと・限界**

- 実機（実際の PC の画面）での目視確認はしていません。確かめたのは、サンプルデータで起こした窓の画面写し（日本語・ライト、英語・ダーク）を見たことと、自動試験です。DPI を変えた実機・文字サイズを変えた実機での見え方は見ていません。
- 設定ファイル（`gui.ini`）の中身と、間隔の既定値・選べる値は変えていません。下の帯の欄を使っていた人は、設定ページで同じ値を選べます。
- 下の帯の右側に出る「新しい版があります」の 1 行は、アプリの更新の話なので「更新」のままです。
- ほかのページに「更新」の言葉が残っているかは、下の帯の文以外は、この版では見直していません。
- 伏せ字・言語の下準備の限りは、0.8.0 の記載のままです。

### English

Includes the changes of 0.8.1. **No new language ships in this version** (Japanese and English only). This version tidies wording and one control.

**The word "update" was used for two things, updating the app and reading the graphs and numbers again. They are now told apart.**

- The interval box in the bar at the bottom of the window is gone. The interval at which the display is read again is chosen in one place only, the settings page (0.5 / 1 / 2 / 5 s are unchanged). Its label there is now "Display refresh interval", with the line "How often the graphs and numbers are read again" under it.
- The pause button in the bottom bar stays. Its text is "Pause display" and "Resume". While paused the bar says "Display paused", and the time of the last reading is shown as "Shown 16:44:18" (it was "Updated 16:44:18"). The pause item on the settings page and the Space key use the same wording.
- The word "update" is kept for updating the app itself (the "Updates" section of the settings, the notice of a newer version, the update page). Japanese has the same split.
- On the settings page the Tab order to the log-on item now follows the order of the rows.
- Tests added: no control other than the settings page's box can set the interval, and the bottom bar's texts never carry the words 更新, "update" or "refresh" on their own (Japanese and English, running and paused). Both `--smoke` and a unit test check this.

**What was not checked, and limits**

- **No check was made by eye on a real PC screen.** What was checked: screenshots of the window started on sample data (Japanese light, English dark) and the automated tests. How it looks on a real machine at other DPI settings or text sizes was not looked at.
- The contents of `gui.ini` and the default and the selectable values of the interval are unchanged. A person who used the box in the bottom bar can choose the same value on the settings page.
- The line "a newer version is available" on the right of the bottom bar is about updating the app, so it keeps the word "Update".
- Apart from the bottom bar, whether other pages still use the word "update" for reading the numbers again was not reviewed in this version.
- The limits of redaction and the language preparation stay as written for 0.8.0.

## 0.8.1

0.8.0 の変更を含みます。**この版に新しい言語は入っていません**（日本語と英語のままです）。自動更新まわりの変更の版です。

**更新の画面を、進み具合が見えて、1 回の操作で終わるものにしました。**

- 「今すぐ確認」で新しい版が見つかると、画面がすぐ「ダウンロード中」に変わります。「確認しています…」とは別の状態です。ダウンロードは、受け取った量と全体（MB）と割合を出し、「取り消し」を押せます。続けて、ダウンロードした版を確かめる表示、準備できた表示、入れ替え中の表示に進みます。
- 取り消した版は、その版については 24 時間は自動で取り直しません。「更新」を押せば、すぐやり直せます。
- ダウンロードは、60 秒のあいだ 1 バイトも進まなければ止め、全体で 2 時間を上限にしました（以前は 15 分の上限で、遅い回線では終わりませんでした）。
- 「更新」を押すと、ダウンロード → 検証 → PCミエルを閉じる → 入れ替え → 新しい版の起動まで、続けて進みます。これまでの「画面を開いたまま 60 秒、何も押さずに待つ」の待ちはありません。SHA-256 と manifest の検査は、これまでどおりです。
- 次のときは始めずに、理由を日本語の文で更新ページに出します: 記録中、管理者の確認（UAC）待ち、点検・診断レポートの実行中、ほかのアプリや別の PCミエルがファイルを使っている、読み取り専用の置き場、ほか。
- 更新の設定が「通知だけ」のときでも、「更新」を押せば入れ替えます（押したことが同意になります）。設定が「オフ」「確認してから」のときは、これまでどおり自動では入れ替えません。
- 起動したとき、前に受け取って準備済みの新しい版が残っていて、設定が「自動」なら、メインの窓を出す前に入れ替えます（小さな窓に「新しい版に入れ替えています…」と出ます）。入れ替えられなければ、そのまま通常に起動し、更新ページに理由を出します。
- 管理者として開いている窓でも、「更新」で入れ替えられます。昇格した窓は受け取りも入れ替えもせず、エクスプローラー経由で通常の権限の `PCMieru.exe --update-now <pid>` を起動して、その側が行います。起動できなかったときは、できなかったことと、管理者として開く設定をオフにする手順を文で出します。詳しくは `docs/ADMIN.md` の「管理者で開いたままの更新」。
- 起動時の入れ替えで失敗が続いても、1 時間 → 6 時間 → 止める（3 回）の既存の歯止めが効きます。

**確かめていないこと・限界**

- **実機での確認は、いまのところ何もしていません。** 次は試験（模擬の部品）では確かめましたが、実際の PC では動かしていません: エクスプローラーに通常権限で起動してもらう経路（COM）、昇格した窓の pid を通常権限から待てるか、起動時の入れ替えが 100 ミリ秒未満という目標（測っていません）、実際の入れ替えと再起動の通し、小さな窓の見え方（DPI を含む）。手順は `docs/ADMIN.md` の手順 C と `tools/update-elev-trial.ps1` に書きましたが、走らせていません。
- 「常に管理者で起動する」をオンにしている PC では、0.8.0 から 0.8.1 へは自動では上がりません（0.8.0 の窓は昇格していて、受け取りも入れ替えもしないため）。いったん手で入れ替える必要があります。0.8.1 以降は、上の経路で入れ替わります。
- 管理者として開いている窓の「更新」は、窓を閉じたあとに別のプロセスが取り直すため、窓が閉じてから新しい版が起動するまで、これまでより少し長くかかります。UAC が切ってある PC や、エクスプローラー自身が管理者の PC では、この経路は使えず、文で知らせるだけです。
- 同じユーザーのほかのプログラムは、`PCMieru.exe --update-now <pid>` を直接呼べます。その場合は「本人が押した」更新として扱われます。権限は上がらず、対象は検証済みの公式の版だけです（同じユーザーは `gui.ini` も書けます）。`docs/ADMIN.md` に書きました。
- 更新のファイルの大きさ（約 82 MB・292 ファイル）は変えていません。1 つの版で変わるファイルは 20 ファイルほど（約 11 MB）と測りましたが、変わった分だけを配る方式は、次以降の版で別に設計します。
- 版の付かない「覚えている文」（更新の設定が選ばれていない、など）は、次に「更新」を押すまで更新ページに残ります。
- 伏せ字・言語の下準備の限りは、0.8.0 の記載のままです。

### English

Includes the changes of 0.8.0. **No new language ships in this version** (Japanese and English only). This is a version of changes to the automatic update.

**The update screen now shows progress and finishes in one action.**

- When "Check now" finds a new version, the screen switches to "Downloading" at once. This is a state separate from "Checking…". The download shows the amount received and the total (MB) and a percentage, with a Cancel button. It then goes on to the display for checking the downloaded version, the ready display and the switching display.
- A version that was cancelled is not fetched again automatically for 24 hours. Pressing Update starts it again at once.
- The download is stopped when not one byte arrives for 60 seconds, with 2 hours as the overall limit (the old limit was 15 minutes, which a slow line could not meet).
- Pressing Update now runs download → verify → close PC Mieru → swap → start the new version in one go. The old wait of 60 seconds with the window open and nothing pressed is gone. The SHA-256 and manifest checks are as before.
- In these cases it does not start, and says why in a plain sentence on the update page: a recording is running, an action is waiting for administrator approval (UAC), a check or a diagnostic report is running, another app or another PC Mieru is using the files, a read-only location, and others.
- Even when the update setting is "notify only", pressing Update switches over (the press is the consent). With "off" or "ask first" it still does not switch by itself, as before.
- At startup, if a version that was fetched and prepared earlier is left over and the setting is "automatic", it is switched in before the main window opens (a small window says "Switching to the new version…"). If it cannot be switched, PC Mieru starts normally and the update page says why.
- A window that is open as administrator can also update with Update. The elevated window neither fetches nor swaps; it asks Explorer to start `PCMieru.exe --update-now <pid>` with normal rights, and that side does the work. If it could not start, the page says so and shows how to turn off the always-as-administrator setting. See "Updating while open as administrator" in `docs/ADMIN.md`.
- If the startup swap keeps failing, the existing brakes still apply: 1 hour → 6 hours → stop (3 tries).

**What was not checked, and limits**

- **Nothing has been checked on a real machine so far.** These were checked in tests (with fake parts) but not run on an actual PC: the path that has Explorer start the process with normal rights (COM), whether normal rights can wait on the elevated window's pid, the target of under 100 ms for the startup swap (not measured), a real swap and restart end to end, and how the small window looks (including DPI). The steps are written as procedure C in `docs/ADMIN.md` and in `tools/update-elev-trial.ps1`, but were not run.
- On a PC with "Always start as administrator" on, 0.8.0 does not update itself to 0.8.1 (the 0.8.0 window is elevated and neither fetches nor swaps). It has to be replaced by hand once. From 0.8.1 on, the path above applies.
- Update from a window open as administrator takes a little longer than before between the window closing and the new version starting, because another process fetches again after the window closes. On a PC with UAC turned off, or where Explorer itself runs as administrator, this path cannot be used and only a sentence says so.
- Another program of the same user can call `PCMieru.exe --update-now <pid>` directly. That is treated as an update the person pressed. Rights do not go up, and only a verified official version can be installed (the same user can also write `gui.ini`). This is written in `docs/ADMIN.md`.
- The size of the update (about 82 MB, 292 files) is unchanged. About 20 files (about 11 MB) change in one version (measured); a way to ship only the changed part will be designed separately in a later version.
- A remembered sentence that carries no version (for example "no update setting chosen") stays on the update page until the next press of Update.
- The limits of redaction and the language preparation stay as written for 0.8.0.

## 0.8.0

0.7.9 の変更を含みます。**この版に新しい言語は入っていません**（日本語と英語のままです）。多くの言語に対応するための下準備と、伏せ字（Redactor）の穴をふさぐ変更の版です。

**報告書・MCP・GUI のコピーを、同じ伏せ字の仕組みに通すようにしました。** 0.7.9 では、文字だけのシリアルの伏せが JSON と Markdown の報告書に限られていました。

- 報告書（`pcmi report`）、MCP の詳細（`get_hardware_details`）、GUI の「コピー」の 3 つの出力が、1 つの Redactor を通ります。3 つを同じ入力で比べる試験（共通の事例表 `RedactionCases`）を足しました。
- MCP の `get_hardware` は、追加のカテゴリを読むときに、そのページ自身が読んだ SMBIOS の写しからシリアルを取って突き合わせます。この追加の読み取りには 8 秒の上限があり、時間切れや失敗のときは、そのページの文字列の値をすべて `<redacted>` にします（伏せる側に倒します）。最初の 1 回の呼び出しが 60〜90 ミリ秒ほど長くなります（手元の測定）。
- `--no-redact` を付けたときは、これまでどおり伏せません。
- MCP のエラーの文面は、例外の型の名前だけになりました（例外の中身の文字列は出しません）。
- MCP の言語の入力を、前後の空白・大文字小文字・`pt_br` の書き方まで受け付けるようにしました（` ja `、`JA`、`pt_br`）。拒否するときの文面も変わりました（「ja か en」「16 文字より長い」）。
- `docs/REDACTION.md` を、この仕組みに合わせて書き直しました。

**多言語対応の下準備をしました。**

- 画面・CLI・MCP の文字列を、言語ごとの資源表（`i18n/<言語>.json`、キー → 訳と原文の版）から引く仕組みにしました。引き順は、選んだ言語 → 英語 → `[キー]` です。複数形は CLDR の形（`キー#one|few|many|other`）に対応します。
- 言語は 11 個を定義済みで、提供しているのは日本語と英語だけです。`--lang` と MCP の言語指定に、提供していない言語を渡すと断ります（CLI は終了コード 2）。言語を選ぶ画面の下地も入れましたが、選べるのは日本語と英語です。
- 単位と日付・時刻の書式を、資源表のキーにしました。数字の書き方は OS の地域設定、単位と書式の型は表示する言語に従います。報告書・MCP の JSON・CLI の `--json` のような機械向けの出力は、言語や地域によらず固定です。
- 擬似ロケール `qps`（文字を約 40% 長くし、アクセント付きにしたもの）を足しました。これで画面を開き、100% と 150% の DPI で文字が切れる箇所を数える試験（切れる箇所の一覧が増えると赤）と、フォントに無い文字の試験を足しました。
- 文字列を資源表の外に直接書くと赤になる番人（I18nGuard）と、単位の直書きが増えると赤になる番人を足しました。番人は、今ある直書きを上限として登録してあり、増えると赤、直して減ったのに表が古いままでも赤になります。
- 翻訳の取り出し・取り込み・検査をする道具（`tools/i18n-export`）と、翻訳の手引き（`docs/i18n/` の GLOSSARY・INSTRUCTIONS・PLURALS）を足しました。取り込む前に、`{count}` などの差し込み、括弧の対応、制御文字・向きを変える文字、16 MB の上限、`_lang` の食い違いを検査します。
- 画面の組み方の変更として、ページの最小の高さを DPI に合わせて決める処理（`PageLayout.GrowToFit`）、設定ページの幅の調整、一覧の DPI 変更時の再配置を入れました。

**確かめていないこと・限界**

伏せ字（REDACT4）

- 組み立て用のコードの出力（construct-code）は、突き合わせの対象にしていません。
- 部品の共有（PartsShare）の見た目には限りがあります。
- 読み取りに応じない機器は、8 秒の上限まで残ることがあります。

言語の下準備（実際の翻訳はまだ入っていません。同梱の `i18n/*.json` は空の枠です）

- 翻訳の道具の限りが残っています。`export --out` が別の言語のファイルを上書きできること。見えない文字の検査が U+061C、C1 制御文字、DEL、U+2028・U+2029、U+FEFF を取りこぼすこと。`_lang` の比較が言語タグの正規化を通らないこと。`cli.help.globals` の `--lang ja|en` の値が訳されても通ること。手で編集して見えない文字を入れても、アプリは表示すること（検査を通す運用が前提です）。次の版（翻訳に入る前）で直す予定です。
- 切れの一覧の試験（`PseudoLocaleLayoutTests` の切れの数える試験）は、この PC のフォントで記録した一覧と比べるため、GitHub の CI（フォントが違い、切れが約 20 か所多く出ました）では走らせません。リリースの前に手元で流します（`RealMachine` の分類）。
- 画面の切れの検査は、手元の 100% と 150% の DPI での擬似ロケールだけです。実機・ほかの DPI・実際の CJK フォントでの表示は確かめていません。DPI が変わった後の一覧の再配置の経路は、試験で通していません。名前のない性能の表示（性能ページの文字）は、時計の揺れで切れ方の数え方がずれることがあります。150% で作った System タブの二重拡大（前からの問題）は直していません。同じ名前の部品が複数あるときは数を 1 に畳みます。英語だけで起きる切れは数えていません。150% の歩き回りの試験は、H1 の退行を捕まえられません。
- 単位の直書きは、次の場所にまだ残っています（番人に上限として登録済み）: CheckFormat 3 か所・BuildCodeStrings 3 か所・SmokeRun 1 か所。CLI・ReportMarkdown・ObservationRules の単位、CpuLiveRowFormatter、NetMeterUi.WithDetail、Started("G") は資源表に移していません。単位の引きは 1 回あたり約 0.3〜0.7 マイクロ秒の確保が増えます（手元の測定）。
- 資源表の外の文字列（Core の理由コード → CLI・MCP → 画面 → Update・Swap・Party の順）は、まだ多く残っています。0.8.x で減らします。
- `--lang` が提供していない言語を断る文面（`core.lang.notavailable`）には、英語の文の中に日本語が入っています（設計上そうしています。言語を増やす前に見直します）。
- ブランド名の扱い（PC Mieru を音訳しない、Parts Life は日本語以外で原語のまま）は、オーナーの確認待ちです。

### English

Includes the changes of 0.7.9. **No new language ships in this version** (Japanese and English only). This is a version of preparation for supporting many languages, plus changes that close gaps in the redaction (Redactor).

**The report, MCP and the GUI copy now go through the same redaction.** In 0.7.9 the hiding of a letters-only serial was limited to the JSON and Markdown reports.

- The three outputs (the `pcmi report` report, the MCP details `get_hardware_details`, and the GUI "copy") go through one Redactor. A test that runs the same input through all three and compares them (a shared case table, `RedactionCases`) was added.
- When MCP `get_hardware` reads extra categories, it takes the serials from the SMBIOS snapshot the page itself read and matches them. That extra read has an 8 s limit; on a timeout or a failure every string value of that page becomes `<redacted>` (it fails closed). The first call takes about 60–90 ms longer (measured on this PC).
- With `--no-redact` nothing is hidden, as before.
- MCP error text is now only the name of the exception type (the exception's own message is not shown).
- The MCP language input now accepts surrounding spaces, any letter case and the `pt_br` spelling (` ja `, `JA`, `pt_br`). The rejection text also changed ("must be ja or en", "longer than 16").
- `docs/REDACTION.md` was rewritten to match.

**Preparation for many languages.**

- Strings in the GUI, CLI and MCP are now looked up in per-language resource tables (`i18n/<language>.json`, key → translation and source hash). The lookup order is the chosen language → English → `[key]`. Plurals follow CLDR forms (`key#one|few|many|other`).
- 11 languages are defined; only Japanese and English are provided. `--lang` and the MCP language setting refuse a language that is not provided (exit code 2 for the CLI). The groundwork for a language picker is in, but only Japanese and English can be chosen.
- Units and date-time formats are now resource keys. The way numbers are written follows the OS region; the unit and the format pattern follow the display language. Machine outputs (the report, MCP JSON, CLI `--json`) stay fixed regardless of language and region.
- A pseudo-locale `qps` (text about 40% longer, with accents) was added. With it, new tests open the screens at 100% and 150% DPI and count where text is cut off (a ratchet: the list going up is red), and check for characters missing from the fonts.
- A guard (I18nGuard) goes red when a string is written outside the resource tables, and another goes red when a unit literal is added. Both register the existing literals as a ceiling; they go red when the count rises, and also when a fix lowers it but the table is left stale.
- A tool to export, import and validate translations (`tools/i18n-export`) and translator guides (`docs/i18n/` GLOSSARY, INSTRUCTIONS, PLURALS) were added. Before an import it checks placeholders such as `{count}`, brace balance, control and direction-changing characters, a 16 MB limit and a `_lang` mismatch.
- Layout changes: the page minimum height is now decided in line with the DPI (`PageLayout.GrowToFit`), the settings page widths are fitted, and list re-layout on a DPI change was added.

**What was not checked, and limits**

Redaction (REDACT4)

- The output for build codes (construct-code) is not matched.
- The cosmetic side of the parts share (PartsShare) has limits.
- A device that does not respond to a read can linger up to the 8 s limit.

Preparation for languages (no real translation ships yet; the bundled `i18n/*.json` are empty shells)

- Limits remain in the translation tool: `export --out` can overwrite another language's file; the hidden-character check misses U+061C, C1 controls, DEL, U+2028/U+2029 and U+FEFF; the `_lang` comparison does not go through language-tag normalisation; the `--lang ja|en` value in `cli.help.globals` passes even if translated; and if hidden characters are put in by hand the app still shows them (passing the check is assumed). These are planned to be fixed in the next version, before translation starts.
- The cut-off list test (the counting test in `PseudoLocaleLayoutTests`) compares with lists recorded with this PC's fonts, so it does not run on GitHub CI (which has other fonts and showed about 20 more cuts). It is run by hand before a release (the `RealMachine` category).
- The cut-off checks cover only the pseudo-locale at 100% and 150% DPI on this machine. Real devices, other DPIs and real CJK fonts were not checked. The re-layout path after a DPI change is not covered by a test. Counts for unnamed performance labels (the performance page) can shift with the clock tick. A double scaling of the System tab created at 150% (an older problem) is not fixed. Several parts with the same name are collapsed to a count of 1. Cuts that occur only in English are not counted. The 150% walk test cannot catch an H1 regression.
- Unit literals remain in: CheckFormat (3), BuildCodeStrings (3), SmokeRun (1) (registered as a ceiling). The units in the CLI, ReportMarkdown and ObservationRules, CpuLiveRowFormatter, NetMeterUi.WithDetail and Started("G") were not moved to the tables. Each unit lookup adds about 0.3–0.7 µs of allocation (measured on this PC).
- Many strings outside the resource tables remain (Core reason codes → CLI and MCP → GUI → Update, Swap, Party). They will be reduced in 0.8.x.
- The sentence refusing an unprovided `--lang` (`core.lang.notavailable`) contains Japanese inside the English sentence (by design; to be revisited before more languages are added).
- The handling of brand names (not transliterating PC Mieru; keeping Parts Life in the original outside Japanese) is waiting for the owner's confirmation.

## 0.7.9

0.7.8 の変更を含みます。

**報告書で、SKU・version などの欄に入っていたシリアルを伏せるようにしました。** 0.7.8 では「OEM がシリアルを入れていた場合は残る」としていたものです。伏せすぎる場合があります（伏せすぎは許容しています）。

- 同じ報告書に出てくるシリアル（system・baseboard・chassis・CPU・メモリ・ストレージ・モニターのシリアル）と同じ文字列が、ほかの文字列の欄に写っていたら、その部分を伏せます。数字を含むシリアルが対象です。短すぎるもの、メーカー名や「未記入」の定型（`Default string` など）に当たるものは対象にしません。
- SKU（`skuNumber`）・system の version・family・chassis の version の 4 欄は、シリアルと同じでなくても、シリアルのような形（長い英数字で、数字を含み、機種名のように文字と空白だけでできていない語）を伏せます。
- 数字を含まない（文字だけの）シリアルは、SKU・system の version・family・chassis の version・基板の product の 5 つの欄の値が丸ごとそのシリアルと同じときだけ、その欄を伏せます（JSON と Markdown の報告書）。
- GUI の「コピー」の文章と、MCP の `get_hardware_details`（基板・メモリ・CPU のページ）にも、同じ突き合わせをかけます。`get_hardware_details` のシリアルは、そのページ自身が読んだ SMBIOS の写しから取ります（追加の読み取りはしません）。取れなかったときは、そのページの文字列の値をすべて `<redacted>` にします。
- 副作用として、8 桁の数字だけのシリアルがあると、同じ並びを含む BIOS の日付の表記なども伏せることがあります。
- 伏せが減る変更はありません。手元の比較（この PC 1 台、v0.7.8 と今回で `pcmi report` を伏せあり・なしで取ったもの）では、hardware 配下で伏せが減った欄は 0、増えた欄も 0、伏せた報告書に出たシリアルは 0 でした。MCP の基板・メモリ・CPU・GPU のページの応答時間は、基板で約 8 ミリ秒の増加のほかは同じでした。
- 内部の変更として、Redactor の突き合わせの試験（変異試験を含む）と、`docs/REDACTION.md` の説明を足しました。

**CI で時々落ちていた、時間に頼る試験を直しました（製品の動きは変わりません）。**

- v0.7.8 のリリース時に、Core の試験が 2 回、時間切れで落ちました（`GuardedStage` の例外の試験、`CpuLive` の PDH 追加の試験、`ProcessMetadataProvider` の「呼び手が諦める」試験）。原因は、試験の中の 5 秒などの実時間の期限が、CI でのスレッドの立ち上がりの遅れと競り合っていたことです。再試行で隠すのではなく、期限を判定から外しました。
- 試験は専用のスレッドで始め、手で解放し、「入った」の合図を待つ形にしました。実時間は、止まったときのための 30 秒の番人にだけ使います。つまり「30 秒までのスレッドプールの遅れには耐える」もので、遅れと無関係になったわけではありません。
- 「呼び手が諦める」試験は、読み取りが戻る前に呼び手が解放されることを確かめる形に強めました（`WaitAsync(ct)` を外す変異で赤になることを確認）。
- 製品側の変更は、`GuardedStage` に試験用の任意の引数を足しただけで、既定では 0.7.8 と同じ動きです。
- 短い実時間の待ちが試験に増えたら赤になる番人（RepoGuardTests）を足しました。今ある 36 ファイル 97 か所は上限として登録してあり、増えると赤、直して減ったのに表が古いままでも赤になります。

**確かめていないこと・限界**

- 文字だけのシリアルが基板の product などに丸ごと入っている場合の伏せは、JSON と Markdown の報告書だけです。MCP の `get_hardware_details` と GUI のコピーには効きません。この PC には文字だけのシリアルがなく、実機では確かめていません（合成の値とコードの読みで確認）。
- 文字だけのシリアルが、5 つの欄の値の一部や、ほかの欄に写っていても、伏せません。
- ストレージ・モニターのシリアルは、`get_hardware_details` の突き合わせの元にしていません。GPU と CPU live のページ、GUI の「型番だけコピー」も突き合わせません。
- 実在の OEM が SKU や version にシリアルを入れているかは、確かめていません（合成の値で確認）。
- 0.7.7 以前や 0.7.8 で共有された報告書には、これらの値が残っている場合があります。
- 試験の直しは、手元（2 コアに固定した場合を含む）の複数周で失敗 0 を確認したものです。旧版の揺れを再現して新版で直ったことを確かめられたのは、`GuardedStage` と `CpuLive` の 2 つで、`ProcessMetadataProvider` の旧版の揺れは再現できていません。この試験は今もスレッドプールに頼っており、30 秒を超えて止まると落ちます。
- 短い待ちの番人は、1 行に書かれた形だけを数えます。`CancellationTokenSource(<ミリ秒>)`、`SpinUntil`、`Task.WhenAny(…, Task.Delay(…))`、複数行に分かれた呼び出し、`Assert.False` を含む行は数えないため、表の 97 か所が短い待ちの全数ではありません。
- `StageAndSensorCache` の「観測されない例外」の試験は、確認する処理を外しても通ってしまいます（前からの問題で、未対応です）。
- GitHub の CI 本体と、Warp の工程の試験は、この版の中身の確認には使っていません。

### English

Includes the changes of 0.7.8.

**The report now hides serials that were put into SKU, version and similar fields.** 0.7.8 said such a serial stays when an OEM puts one there. This can hide too much; over-hiding is accepted.

- If a string that equals a serial elsewhere in the same report (system, baseboard, chassis, CPU, memory, storage, monitor serial) appears in another string field, that part is hidden. Only serials that contain a digit count. Values that are too short, or are a maker name or a "not filled" placeholder (such as `Default string`), do not count.
- The four fields SKU (`skuNumber`), system version, family and chassis version also lose serial-shaped words (long alphanumeric, containing a digit, not made of letters and spaces like a model name), even if they do not equal a serial.
- A serial with no digit (letters only) is hidden only when the whole value of one of five fields (SKU, system version, family, chassis version, baseboard product) equals it (JSON and Markdown reports).
- The GUI "copy" text and the MCP `get_hardware_details` (board, memory and CPU pages) get the same matching. For `get_hardware_details` the serials come from the SMBIOS snapshot the page itself read (no extra read). If they cannot be had, every string value of that page becomes `<redacted>`.
- A side effect: an 8-digit serial can also hide the same run of digits elsewhere, such as in a BIOS date.
- Nothing is hidden less than before. In a comparison on hand (this one PC, `pcmi report` with and without redaction on v0.7.8 and this version), no hardware field became less hidden, none became more hidden, and no serial appeared in the redacted report. The MCP board, memory, CPU and GPU page times were the same except about 8 ms more for the board.
- Internal: tests for the matching (with mutation checks) and the explanation in `docs/REDACTION.md`.

**A time-dependent Core test that sometimes failed in CI is fixed (the product does not change).**

- At the v0.7.8 release two Core tests failed on timing (the `GuardedStage` exception test, the `CpuLive` PDH-add test and the `ProcessMetadataProvider` "caller that gives up" test). The cause was a real-time deadline such as 5 s inside a test racing the thread start-up delay in CI. Instead of hiding it with a retry, the deadline was taken out of the verdict.
- The tests now start on a dedicated thread, release by hand and wait for an "entered" signal. Real time is used only as a 30 s guard for a hang. So they tolerate a thread-pool delay of up to 30 s; they are not independent of it.
- The "caller that gives up" test now proves that the caller is released before the read returns (it goes red when `WaitAsync(ct)` is removed).
- The only product change is an optional test-only argument on `GuardedStage`; by default it behaves as in 0.7.8.
- A guard (RepoGuardTests) goes red when a test gains a short real-time wait. The existing 36 files and 97 places are registered as a ceiling; it goes red when the count rises, and also when a fix lowers it but the table is left stale.

**What was not checked, and limits**

- The whole-value hiding of a letters-only serial (for example as the whole baseboard product) applies to the JSON and Markdown reports only, not to the MCP `get_hardware_details` or the GUI copy. This PC has no letters-only serial, so it was not checked on a real machine (synthetic values and a code reading only).
- A letters-only serial that appears as part of one of the five fields, or in other fields, is not hidden.
- Storage and monitor serials are not a matching source for `get_hardware_details`. The GPU and CPU live pages and the GUI "copy model only" are not matched either.
- Whether any real OEM puts a serial in the SKU or version is not checked (synthetic values only).
- Reports shared with 0.7.7, 0.7.8 or earlier may still contain these values.
- The test fix was checked with several runs without a failure on this machine (including a run pinned to 2 cores). Reproducing the old flake and seeing it fixed worked for `GuardedStage` and `CpuLive`; the old `ProcessMetadataProvider` flake could not be reproduced. That test still depends on the thread pool and fails if it stalls for more than 30 s.
- The wait guard counts single-line forms only. It does not count `CancellationTokenSource(<ms>)`, `SpinUntil`, `Task.WhenAny(…, Task.Delay(…))`, calls split over lines, or lines with `Assert.False`, so the 97 places are not every short wait.
- The "unobserved exception" test of `StageAndSensorCache` still passes when the code it checks is removed (a long-standing problem, not addressed).
- GitHub CI itself and the Warp stage tests were not used to check the content of this version.

## 0.7.8

0.7.7 の変更を含みます。

**報告書（`pcmi report`・GUI の報告書・MCP の出力）で、その 1 台を特定できる識別子を、さらに伏せるようにしました。**

- GPU の LUID（`hardware.gpus[].luid`、システム情報側の GPU の `id`）を伏せるようにしました。0.7.7 までは残っていました。
- ネットワーク機器の GUID（システム情報側の NIC の `id`）を伏せるようにしました。0.7.7 の注では「残す」としていたものを、「伏せる」に改めました。
- 所見の id や、GPU に名前が無いときの代わりの名前に LUID が入ることがあるため、文字列の中の `luid_0x…_0x…` の形も `luid_<id>` に置き換えるようにしました。GPU が 2 枚あると、伏せた後の所見 id は同じ文字になります（所見の種類と GPU 名は残ります）。
- すでに伏せていたもの（変更なし）: SMBIOS のシリアル（system・baseboard・chassis）、メモリ・ストレージのシリアル、モニターの EDID シリアル、MAC アドレス、SSID・BSSID、IP。
- 残すもの: メーカー・モデル・ベンダー名、プロセスのイメージ名、exe の版情報（会社名・製品名・説明・版）、署名者、ドライバ版、OS 版、BIOS の情報、USB の VID/PID。診断の本体で、1 台ごとには変わらない値として扱っています。
- Windows のプロダクト ID・システム UUID・資産タグ・ボリュームのシリアルと GUID などは、報告書のモデルにその欄が無く、集めていません（モデルの定義で確かめました。一部は収集のコードも読みましたが、全項目ではありません）。
- GUID の形を一括で伏せる規則は入れていません。チェック履歴の runId・パーティションの種類・デバイスのクラスなど、診断に要る GUID があるためです。
- 伏せが減る変更はありません。手元の比較（この PC 1 台、`pcmi report` を伏せあり・なしで取ったもの）では、伏せたパスは 28 から 31 に増え、減ったものは 0 でした。
- 内部の変更として、各識別子に目印の値を入れて、伏せなければ見えることと、伏せれば消えることを確かめる試験を足しました。分類表の試験の表も更新しました。試験の補助（`ReportFieldWalker`）は、総称でないコレクションや辞書、`Guid` の欄を見逃さないようにしました。
- `usb[].parentId` の説明を、実装どおりに直しました（親の名前は FriendlyName、なければ DeviceDesc、なければ BusReportedName）。

**確かめていないこと**

- SKU（`board.details.system.skuNumber`）・version・partNumber などに、OEM がシリアルを入れていた場合は、そのまま残ります（型番として残す方針のため）（合成の値で確かめました。実在の OEM がそうしているかは未確認）。
- 根の USB ハブの親（ホストコントローラー名）は、0.7.7 から伏せているため、どのコントローラーの下かは報告書から読めません。
- GPU が 2 枚ある機械、GUI のコピー、MCP の `get_check_history`・`get_parts_life`・`get_hardware_history`・Windows* 系のツールの実機は、確かめていません。
- 所見に GPU 温度のものが実機で出なかったため、所見 id に LUID が入る経路は、実機では確かめていません（合成データの試験のみ）。
- `pcmi hw`・`health`・`proc`・`perf` の画面は、手元に出すだけで Redactor を通りません。
- 0.7.7 以前に共有された報告書には、これらの識別子が残っている場合があります。

### English

Includes the changes of 0.7.7.

**The report (`pcmi report`, the GUI report and the MCP output) now hides more identifiers that single out one machine.**

- The GPU LUID (`hardware.gpus[].luid` and the GPU `id` on the system-information side) is now hidden. It was kept up to 0.7.7.
- The network adapter GUID (the NIC `id` on the system-information side) is now hidden. The 0.7.7 notes said it was kept; this changes it to hidden.
- A LUID can appear in an observation id, or in the stand-in name used when a GPU has no name, so the `luid_0x…_0x…` shape inside any string is also replaced with `luid_<id>`. With two GPUs, the observation ids look the same after redaction (the observation kind and the GPU name are kept).
- Already hidden (unchanged): SMBIOS serials (system, baseboard, chassis), memory and storage serials, the monitor EDID serial, MAC addresses, SSID and BSSID, IP addresses.
- Kept: maker, model and vendor names, process image names, the exe's version information (company, product, description, version), the signer, driver versions, OS version, BIOS information, USB VID/PID. These are the core of a diagnosis and are treated as values that do not differ per unit.
- The Windows product id, system UUID, asset tag, volume serial and GUID and the like have no field in the report models and are not collected (checked in the model definitions; the collection code was read for some of them, not for all).
- No rule hides every GUID-shaped value. Some GUIDs are needed for a diagnosis, such as the check-history run id, the partition type and the device class.
- Nothing is hidden less than before. In a comparison on hand (this one PC, `pcmi report` taken with and without redaction), the number of hidden paths went from 28 to 31 and none became visible.
- Internal change: a test now puts a marker value into each identifier and checks that it shows up without redaction and is gone with it. The classification test table is updated. The test helper (`ReportFieldWalker`) no longer misses non-generic collections, dictionaries and `Guid` fields.
- The description of `usb[].parentId` now matches the implementation (the parent's name is FriendlyName, else DeviceDesc, else BusReportedName).

**What was not checked**

- If an OEM puts a serial into the SKU (`board.details.system.skuNumber`), version, partNumber or the like, it stays in the report, because these are kept by the owner's instruction (checked with synthetic values; whether any real OEM does this is not checked).
- The parent of a root USB hub (the host controller name) has been hidden since 0.7.7, so the report no longer shows which controller a device is under.
- A machine with two GPUs, the GUI copy, and a real machine for MCP `get_check_history`, `get_parts_life`, `get_hardware_history` and the Windows* tools were not checked.
- No GPU temperature observation appeared on the real machine, so the path where a LUID enters an observation id was checked with synthetic data only.
- The screens of `pcmi hw`, `health`, `proc` and `perf` only print locally and do not go through the Redactor.
- Reports shared with 0.7.7 or earlier may still contain these identifiers.

## 0.7.7

0.7.6 の変更を含みます。

**報告書（`pcmi report`・GUI の報告書・MCP の出力）で、利用者が名付けられる名前を、さらに伏せるようにしました。**

- ネットワークの詳細にある「説明」（Windows でいう接続名）を伏せるようにしました。0.7.6 までは、この欄は伏せておらず、持ち主の名前などを入れた接続名があれば、そのまま報告書に残りえました。
- システム情報側のネットワーク機器名（MCP の `get_report` と `get_system_summary`）も伏せるようにしました。`pcmi report` の出力では、0.7.6 でも伏せていました。MCP の 2 つの経路では伏せていませんでした。
- USB 機器の「親機器」の欄を伏せるようにしました。この欄は親の機器の名前（に VID/PID を添えた文）で、親自身の名前の欄は伏せていたのに、同じ値が子の欄には出ていました。
- 電源プラン・プロセスの持ち主（owner）・プロセスのパスは、標準のものだけ残し、ほかは伏せるようにしました。
  - 標準のもの: 標準 4 つの電源プラン（日本語名を含む）、SYSTEM などの標準のアカウント、Windows・Program Files・ProgramData\Microsoft・AppData の下のパス。
  - `..` を含むパス（`C:\Windows\..\Users\...` のように標準の外へ出るもの）は、標準として扱わず伏せます。
  - 標準の範囲は、こちらで決めた線です。診断で足りなくなる場合があるので、伏せすぎと感じたときは知らせてください。
- 伏せが減る変更はありません。手元の比較（この PC 1 台、`pcmi report` を伏せあり・なしで取って比べたもの）では、伏せで変わった欄は、伏せると決めた欄だけでした。
- 内部の変更として、報告書に出る文字列の欄を全部分類し、新しい欄を足したときに分類しないと試験が落ちるようにしました。分類表は `docs/REDACTION.md` です。

**確かめていないこと**

- GUI の画面の目視。GUI の試験は通っていますが、報告書の画面を見て確かめてはいません。
- MCP の `get_process` の実機。プロセスの owner とパスの伏せは、合成のデータの試験で確かめました。`pcmi proc` で実在のプロセスの値を読むことはしましたが、これは Redactor を通りません。
- プリンター名・共有名・ウィンドウタイトル・タスクの名前は、報告書のモデルにその欄が無いので、対象外です。
- `pcmi proc` と `pcmi perf` は、手元に出すだけで Redactor を通りません。
- 日本語の Windows でローカライズされた標準アカウント名は、標準と見分けられず、伏せる側になります。
- 電源プランの日本語名は標準 4 つだけです。メーカー（OEM）の独自のプランは伏せます。
- 画像名・exe の版情報（会社名・製品名・説明）・署名者・NIC の GUID・SMBIOS の文字列は、これまでどおり残しています（ハードウェアやソフトの作者が決める値として扱っています）。人が付けた exe 名などは、ここから特定される可能性があります。
- 0.7.6 より前の版で、どこまで漏れていたかは調べていません。

### English

Includes the changes of 0.7.6.

**The report (`pcmi report`, the GUI report and the MCP output) now hides more names that a user can give.**

- The "description" in the network details (what Windows calls the connection name) is now hidden. Up to 0.7.6 this field was not hidden, so a connection name containing the owner's name or the like could stay in a report.
- The network adapter name on the system-information side (MCP `get_report` and `get_system_summary`) is now hidden as well. In the output of `pcmi report` it was already hidden in 0.7.6; the two MCP paths did not hide it.
- The "parent device" field of a USB device is now hidden. It holds the parent's name (with its VID/PID), and the parent's own name field was hidden, yet the same value showed up in the child's field.
- The power plan, the process owner and the process path are kept only when they are standard, and hidden otherwise.
  - Standard: the 4 stock power plans (including their Japanese names), standard accounts such as SYSTEM, and paths under Windows, Program Files, ProgramData\Microsoft and AppData.
  - A path with a `..` segment (such as `C:\Windows\..\Users\...`, which climbs out of a standard folder) is not treated as standard and is hidden.
  - The range of "standard" is a line we drew ourselves. It may leave too little for a diagnosis, so please tell us if you find it hides too much.
- Nothing is hidden less than before. In a comparison on hand (this one PC, `pcmi report` taken with and without redaction), the fields that differed were only the fields that are meant to be hidden.
- Internal change: every string field of the report is now classified, and a test fails when a new field is added without being classified. The table is in `docs/REDACTION.md`.

**What was not checked**

- The GUI screen was not looked at. The GUI tests pass, but the report screen was not inspected.
- MCP `get_process` on a real machine. Hiding the process owner and path was checked with tests on synthetic data. Values of real processes were read with `pcmi proc`, which does not go through the Redactor.
- Printer names, share names, window titles and scheduled-task names are out of scope: the report model has no such field.
- `pcmi proc` and `pcmi perf` only print locally and do not go through the Redactor.
- Localized standard account names on a Japanese Windows cannot be told from other names and are hidden.
- Only the 4 stock power plans are known in Japanese. A maker's (OEM) own plan is hidden.
- Image names, the exe's version information (company, product, description), the signer, the NIC GUID and SMBIOS strings are kept as before (treated as values set by the hardware or the software's author). A person-made exe name and the like could identify someone from these.
- How much was exposed in versions before 0.7.6 was not investigated.

## 0.7.6

0.7.5 の変更を含みます。

**「PCの構成」で、詳細の項目名が英語のキー名のまま出ていたものに、表示名を付けました。**

- 詳細の一覧で、項目名が `biosRomSizeBytes` を単語に切った形（「Bios Rom Size Bytes」など）のまま、日本語表示でも出ていた約 77 項目に、日本語と英語の表示名を付けました。表示の変更だけで、値や読み方は変えていません。
- 同じ部品の中で、同じ表示名の行が 2 つ並ばないようにしました（CPU の最大クロックの行など。複数の CPU パッケージの PC の形も、試験用のデータで確かめました）。基板の部品の「システム」「シャーシ」の記録と基板自身の項目で、表示名が重なる件は直していません。

**「PCの構成」でバッテリーの部品を選ぶと例外になる不具合を直しました。**

- 原因は、バッテリーの詳細にある「status（充電の状況）」の項目を、値の包み（status・source・value を持つ入れ物）と取り違えていたことです。包みの判定を、status が文字列のものだけに改めました。この項目の表示名は「充電の状況」です。
- **この PC にはバッテリーが無く、実機のバッテリーでは確かめていません。** 試験は合成のデータ（バッテリーの詳細をすべて入れた架空の値）だけです。

**報告書の伏せ字の判定を、値の包みの判定とそろえました。**

- 伏せ字の処理も、包みを「status という名前の項目があるもの」で見分けていたため、詳細に status 項目を持つ部品と取り違える余地がありました（いまのデータの形では、取り違えは起きていませんでした）。上と同じ判定（status が文字列）にそろえました。
- 伏せるキー（シリアル番号など）の包みは、値を伏せるだけで、その source と detail は読み飛ばしていました。これらにも、文の中身による伏せ（ユーザー名・PC 名・パス・MAC・IP）を掛けるようにしました。
- 伏せが減る変更はありません。手元の比較では、変更の前後で違いが出たのは伏せが増える側だけでした。

**CPU の「現在のクロック」の表示名を「起動時のクロック（SMBIOS）」に直しました（GUI と `pcmi`）。**

- この値は、SMBIOS（ファームウェアの記録）にある起動時の速度で、いまの速度ではありません。表示名の変更だけで、値は同じです。同じ値の「最大クロック」にも「（SMBIOS）」を添えました（GUI）。

**管理者での起動について、プロセスごとの通信量の測定を `docs/ADMIN.md` に足しました。**

- この PC（1 台・通信量の計測は 1 種類のプロセスだけ）で、通常の権限と管理者の窓の両方から「通信量を計測」を実行しました。測った範囲では、同じ通信を繰り返すプロセス 1 つの表示は、どちらも同じ程度（約 25 kbps 前後。管理者側の 1 回だけ 46 kbps）で、差は見られませんでした。管理者にして変わったのは、計測のたびの Windows の確認（UAC）が出なくなる点でした（この PC は確認なしで昇格する設定のため、確認の画面は見ていません）。
- ほかのユーザーやシステム側のプロセスの通信量は測っていません。

**確かめていないこと**

- 実機のバッテリー（この PC に無い）。
- UAC の確認の画面と、そこで「いいえ」を選んだとき（この PC の設定では画面が出ません）。別のユーザーの管理者アカウントでの昇格。
- 通信量の測定は、1 台・1 種類のプロセス・各 1 回です。ほかの PC、ほかのプロセスでは測っていません。
- 2 つのバッチ（`.cmd`）は、この版の zip にも入れていません。理由は 0.7.4・0.7.5 と同じです。

### English

Includes the changes of 0.7.5.

**"PC Parts": details rows that showed an English key name now have display names.**

- About 77 rows of the details list showed their JSON key cut into words ("Bios Rom Size Bytes" and so on), in Japanese too. They now have Japanese and English display names. Only the display changed; values and how they are read did not.
- Two rows of one part no longer carry the same display name (the CPU maximum clock row, for one; the shape of a PC with several CPU packages was checked with test data). Where the board's "system" and "chassis" records repeat the names of the board's own fields, that was not fixed.

**Choosing the battery part in "PC Parts" no longer throws an exception.**

- The cause: the battery's details have a member called "status" (charge status), and it was taken for a value wrapper (the container with status, source and value). A wrapper is now recognised only when its status is a string. The display name of that member is "Charge status".
- **This PC has no battery, and this was not checked on a real battery.** The tests use synthetic data only (an invented battery with all its details filled in).

**The report redaction now judges a value wrapper the same way.**

- Redaction also recognised a wrapper by "has a member named status", so a part whose details have a status member could be mistaken for one (with the data as shaped today, no such mix-up happened). It now uses the same rule (status is a string).
- For a wrapper under a hidden key (a serial number and the like), only the value was hidden and its source and detail were skipped. They now also get the content-based hiding (user name, PC name, paths, MAC, IP).
- Nothing is hidden less than before. In a comparison on hand, the only differences before and after were where more was hidden.

**The CPU "Current clock" is now "Boot-time clock (SMBIOS)" (GUI and `pcmi`).**

- The value is the boot-time speed recorded in SMBIOS (firmware), not the speed now. Only the display name changed; the value is the same. The "Maximum clock" row, which has the same source, also got "(SMBIOS)" (GUI).

**Per-process network traffic as administrator: a measurement added to `docs/ADMIN.md`.**

- On this PC (one PC, and one process that generates traffic), "Measure traffic" was run from a normal-rights window and from an administrator window. In what was measured, the display for that one process, which repeats the same requests, was about the same in both (around 25 kbps; one 46 kbps reading on the administrator side), and no difference was seen. What changed with administrator rights was that the Windows prompt (UAC) at each measurement no longer appears (this PC elevates without showing a prompt, so the prompt itself was not seen).
- The traffic of other users' and system-side processes was not measured.

**What was not checked**

- A real battery (this PC has none).
- The UAC prompt itself and answering "No" at it (this PC's setting shows no prompt). Elevating from another administrator account.
- The traffic measurement is one PC, one process, one capture each. Other PCs and other processes were not measured.
- The two batches (`.cmd`) are not in this version's zip either, for the same reason as 0.7.4 and 0.7.5.

## 0.7.5

0.7.4 の変更を含みます。

**「PCの構成」で、詳細が空になる不具合を直しました。**

- マザーボードを選んで詳細の一覧をスクロールしたあと、ストレージのドライブやボリューム（C: など）を選ぶと、詳細が空（列見出しだけ）になることがありました。部品を切り替えたときに、一覧を先頭に戻すようにしました。
- 一覧の行の間に空白の帯が出ることがあった件も、同じ操作で出ていた分は、この修正のあと出なくなりました（実アプリで確認）。同じ原因かどうかは確かめていません。

**設定に「常に管理者で起動する」を加えました（任意・既定はオフ）。**

- オンにすると、通常の権限で起動したときに PCミエル自身が管理者で開き直します。**起動のたびに Windows の確認（UAC）が 1 回出ます。** タスク マネージャーの置き換え（IFEO）経由の起動も同じです。次の起動から効きます。元に戻すには、チェックを外します。
- UAC で「いいえ」を選ぶと、通常の権限のまま開きます。実行ファイルの権限の要求（`app.manifest`）は今まで通りで、PCミエルは管理者を要求しません。ドライバは足していません。
- 管理者で開いている間は、自動更新はできません（設定をオンにしたままだと毎回です。更新したいときは一度オフにしてください）。
- 管理者で読める項目が増える場合は、その項目に「管理者で起動すると読める場合があります」と出ます。根拠のある項目だけです。
- 何が増えて、何がドライバなしでは読めないままかは `docs/ADMIN.md` にまとめました。

**この PC（Windows 11・1 台・1 回ずつ）での測定結果**

- `pcmi` の読み取り 1,868 項目を、通常の権限と管理者で比べました。状態が違ったのは 88 項目で、うち権限の差は 30 項目でした。
- 管理者で読めるようになったもの: ストレージの健康状態 2 台、システム側のプロセスの詳細（実行形式・コマンドライン・効率モード・持ち主）27 項目。
- 管理者でも変わらなかったもの: CPU 温度、GPU のファン回転率・制限理由、バッテリー（この PC には無し）は、どちらも「非対応」。メモリのタイミングや XMP、MSR 由来の温度・クロックは、ドライバが要るため PCミエルでは読みません。
- プロセスごとの通信量が管理者で増えるかは、この比較では測っていません。

**確かめていないこと**

- 管理者で開き直す操作は、この 1 台で、設定をオンにして通常の権限から起動し、管理者の窓が 1 つだけ開いて、約 50 秒たっても窓や印が増えないことを確かめました（タスク マネージャー経路の引数でも同じ、2026-12-14）。ただし、この PC の UAC の設定は確認の画面を出さずに昇格する設定のため、**確認の画面そのものと、そこで「いいえ」を選んだときは見ていません**（「いいえ」のときの動きは試験で確かめています）。別のユーザーの管理者アカウントで昇格した場合、UAC の設定が違う PC、Web を開く操作が管理者で開くかどうか、管理者の既存の窓への前面化は、試していません。
- 2 つのバッチ（`.cmd`）は、この版の zip にも入れていません。理由は 0.7.4 と同じです。

### English

Includes the changes of 0.7.4.

**The "PC Parts" details pane no longer goes empty.**

- After choosing the motherboard and scrolling its details list, choosing a storage drive or volume (C: and so on) could leave the details empty (column headings only). The list now goes back to its first row when you switch parts.
- Blank bands between rows that appeared with the same steps also stopped appearing after this fix (seen in the real app). Whether they share a cause was not established.

**A new setting, "Always run as administrator" (optional, off by default).**

- When on, PC Mieru relaunches itself as administrator if it was started normally. **Windows asks for confirmation (UAC) once at every start.** Starting through the Task Manager replacement (IFEO) does the same. It takes effect from the next start. Untick it to go back.
- Answering "No" at UAC opens PC Mieru with normal rights. The executable's rights request (`app.manifest`) is unchanged: PC Mieru does not ask for administrator rights, and no driver was added.
- While running as administrator, automatic update is not possible (with the setting left on, that is every time; turn it off once when you want to update).
- Where administrator rights may make an item readable, the item says "May be readable if started as administrator". Only items with a basis for that carry the hint.
- What it adds, and what stays unreadable without a driver, is in `docs/ADMIN.md`.

**Measured on this PC (Windows 11, one PC, one capture each)**

- 1,868 readings of `pcmi` were compared between normal rights and administrator. 88 differed in status, 30 of them because of rights.
- Readable as administrator: storage health of 2 drives, and 27 details (architecture, command line, efficiency mode, owner) of system-side processes.
- Unchanged as administrator: CPU temperature, GPU fan percent and limit reasons, and the battery (none on this PC) are "unsupported" in both. Memory timings and XMP, and MSR-based temperatures and clocks, need a driver and are not read by PC Mieru.
- Whether administrator rights add per-process network traffic was not measured in this comparison.

**What was not checked**

- The relaunch was tried by hand on one PC only: with the setting on, starting with normal rights opened exactly one elevated window, and about 50 seconds later no further window or marker had appeared (the same with the Task Manager arguments; 2026-12-14). The UAC setting of that PC elevates without showing a prompt, so **the prompt itself, and answering "No" at it, were not seen** (the behaviour on "No" is covered by tests). Elevating from another administrator account, PCs with other UAC settings, whether opening a web page opens the browser elevated, and bringing an existing elevated window forward were not tried.
- The two batches (`.cmd`) are not in this version's zip either, for the same reason as 0.7.4.

## 0.7.4

0.7.3 の変更を含みます。

**PCミエルを Windows のタスク マネージャーの代わりに開けるようになりました（任意）。**

- タスクバーの右クリックの「タスク マネージャー」や Ctrl+Shift+Esc で、PCミエルのプロセス画面が開きます。窓がすでにあれば、新しく作らずにその窓を前に出します。連打しても窓は増えません。
- 置き換えと元に戻す操作は、リポジトリの `assets` フォルダにある 2 つのバッチ（`PCMieru-Replace-TaskManager.cmd`・`PCMieru-Restore-TaskManager.cmd`）です。管理者権限が要ります（自動で昇格を求めます）。元に戻す側は、置き換えで書いた値だけを消します。
- プロセス画面の「Windows タスク マネージャーを開く」で、本物のタスク マネージャーを開けます。置き換えたままでも、本物が PCミエルに戻されることはありません。
- 2 つのバッチは、この版の zip には入れていません。0.7.3 以前の更新器は、zip に `.cmd` があると更新を受け付けないためです。この版が行き渡ってから、のちの版の zip に入れる予定です。それまでは、リポジトリから取って `PCMieru.exe` と同じフォルダに置いて使ってください。手順は `docs/TASKMGR.md` にあります。
- 窓が固まっているときは、その窓を前に出さず、新しく起動します。

**Windows の診断（MCP）に、読める項目が加わりました。**

- `get_windows_crash_timeline` に、WHEA-Logger（ハードウェアエラーの記録）の前後関係と、予期しない電源断（Kernel-Power 41）の詳細の有無が加わりました。文面は出さず、決まった語彙だけを返します。
- `get_display_protection` が、Miracast など間接出力につながった画面を `indirectOutput` として区別します。
- イベントログの照会が、項目が多いと Windows に拒否される問題を直しました。

**CI で時間に左右されて落ちることがあった試験を、さらに直しました。** 製品の動作は変わりません。

**確かめた範囲**

- タスク マネージャーの置き換えは、RTX 5070 を積んだ Windows 11 の 1 台で、置き換え・元に戻す・再度の置き換え、3 通りの起動、最小化からの前面化、本物の起動を試しました（2026-12-13）。ほかの Windows の版や、UAC の設定が違う PC では試していません。
- WHEA の記録と `indirectOutput` は、該当する記録や機器が無い PC で試したため、実データでの確認はまだです。

### English

Includes the changes of 0.7.3.

**PC Mieru can now open in place of Windows Task Manager (optional).**

- Taskbar right-click "Task Manager" and Ctrl+Shift+Esc open the Processes page of PC Mieru. If a window already exists it is brought to the front instead of a new one; pressing the keys repeatedly does not add windows.
- Replacing and restoring are two batches in the repository's `assets` folder (`PCMieru-Replace-TaskManager.cmd` and `PCMieru-Restore-TaskManager.cmd`). They need administrator rights (they ask for elevation themselves). Restore deletes only the value that Replace wrote.
- **Open Windows Task Manager** on the Processes page opens the real Task Manager, and it is not handed back to PC Mieru while the replacement is on.
- The two batches are not in this version's zip: updaters of 0.7.3 and older refuse a zip that contains a `.cmd`. They are planned for the zip of a later version, after this version has spread. Until then, take them from the repository and put them in the same folder as `PCMieru.exe`; the steps are in `docs/TASKMGR.md`.
- If the existing window is not responding, it is not brought forward and a new one is started.

**The Windows diagnostics (MCP) can read more.**

- `get_windows_crash_timeline` adds the context of WHEA-Logger (hardware error records) and whether details of an unexpected power loss (Kernel-Power 41) exist. No message text is shown, only a fixed vocabulary.
- `get_display_protection` tells apart a display connected through an indirect output such as Miracast, as `indirectOutput`.
- Event-log queries no longer get rejected by Windows when they list many event IDs.

**More tests that sometimes failed on CI depending on timing were fixed.** The product's behaviour does not change.

**What was checked**

- The replacement was tried on one Windows 11 PC with an RTX 5070: replace, restore and replace again, three ways of starting, bringing a minimized window forward, and opening the real Task Manager (2026-12-13). Other Windows versions and PCs with other UAC settings have not been tried.
- WHEA records and `indirectOutput` were tried on a PC with no such records or devices, so they are not yet confirmed with real data.

## 0.7.3

0.7.2 の変更を含みます。

**Windows の診断（MCP）が、読み切れなかった所を正しく伝えるようになりました。**

- 失敗したサービス・ドライバの「今の状態」を、全部のサービス・ドライバまで探すようにしました。0.7.2 では、名前順で後ろの方（Windows Update、Defender、NVIDIA のカーネルドライバなど）に状態が付かないことがありました。
- 読む件数の上限に当たったとき、「この時刻以降は完全に読めた」という時刻（`completeFromUtc`）を返します。その時刻を `endUtc` に渡すと続きを読めます（境界の時刻の記録は重なることがあります）。順序を確かめられないときは、境界を返さず理由（`orderUnverified`）を返します。
- ツールの引数に説明を付けました。「見つからなかった」は「起きていない」とは限らないこと、管理者が要る読み取りは `get_windows_admin_guidance` を案内することを、サーバーの説明にも書きました。`energy report` の案内コマンドを、コマンド プロンプトで実行する形にそろえました。
- クラッシュのモジュール名などで、公開してよい既知の名前（`ucrtbase.dll`・`coreclr.dll`・`nvwgf2umx.dll`、信頼性モニターの `EventLog`・`UserPnp`）を、伏せ字にせず出します。

**報告に役立つ項目が加わりました。** 環境が違う PC で試した結果を、報告しやすくするためです。

- `get_hardware_details`（GPU）に、GPU の種別（`kind`・内蔵／単体）とその判定の根拠、取り外せる GPU か（`detachable`）が加わりました。読めないときは「取得できません」と理由を出します。
- `get_display_protection` の各行に、その画面をつないでいる GPU のメーカー（`adapterVendor`・`nvidia`／`amd`／`intel`／`other`／`unknown`）が加わりました。GPU の型番や識別子は出しません。

**確かめた範囲**

- 実機での試験は、RTX 5070 を 1 枚積んだ PC（NVIDIA）で行いました（2026-12-12〜13）。この PC では、GPU は単体・取り外せない、3 画面とも `nvidia` と出ます。外付け GPU（`detachable` が真になる場合）、AMD・Intel の GPU、複数メーカーの GPU を積んだ PC は、実機では確かめていません。報告をお待ちしています。
- CI で時間に左右されて落ちることがあった試験を、時計ではなく出来事の順で待つように直しました。製品の動作は変わりません。

### English

Includes the changes of 0.7.2.

**The Windows diagnostics (MCP) now say clearly what they could not read to the end.**

- The "current state" of a failed service or driver is now searched through all services and drivers. In 0.7.2 some names late in the list (Windows Update, Defender, the NVIDIA kernel driver and others) could be left without a state.
- When a read hits its count limit, the tools return the time from which everything was read in full (`completeFromUtc`). Pass it as `endUtc` to read on (records at the boundary time can repeat). When the order cannot be confirmed, no boundary is returned and the reason `orderUnverified` is given instead.
- Tool arguments now have descriptions. The server description says that "nothing found" does not always mean "did not happen", and that for reads that need administrator rights it points to `get_windows_admin_guidance`. The `energy report` guidance command is now written for Command Prompt.
- Known public names (`ucrtbase.dll`, `coreclr.dll`, `nvwgf2umx.dll`, and the Reliability Monitor sources `EventLog` and `UserPnp`) are shown instead of being redacted.

**Fields that help a compatibility report are added**, so that results from other kinds of PC are easy to report.

- `get_hardware_details` (GPU) adds the GPU kind (`kind`: integrated or discrete) with how it was decided, and whether the GPU is detachable (`detachable`). When it cannot be read, it says "not available" with the reason.
- Each row of `get_display_protection` adds the maker of the GPU the display is connected to (`adapterVendor`: `nvidia`, `amd`, `intel`, `other` or `unknown`). No GPU model or identifier is shown.

**What was checked**

- The real-machine trial ran on a PC with one RTX 5070 (NVIDIA) (2026-12-12 to 13). On this PC the GPU shows as discrete and not detachable, and all 3 displays show `nvidia`. External GPUs (where `detachable` would be true), AMD and Intel GPUs, and PCs with GPUs from several makers were not tried on real machines. Reports are welcome.
- Tests that could fail in CI depending on timing now wait for events instead of the clock. The product's behaviour does not change.

## 0.7.2

0.7.1 の変更を含みます。

**Windows の不調をたどる診断が MCP に加わりました。** 通常の権限で読むだけで、設定は変えません。呼ばれたときだけ読み、常に伏せ字です。

- `get_windows_crash_timeline`: アプリの異常終了・ハング、.NET の例外、WER、ブルースクリーン、表示ドライバーのタイムアウト、予期しない電源断を、前後 15 分の更新・ドライバー導入・サービス失敗と並べた時系列で返します。「近い」とは言いますが、原因とは断定しません。
- `get_windows_reliability`（信頼性モニターの記録と安定性指数）・`get_windows_failures`（失敗したサービス・ドライバー、Windows Update の失敗、ドライバーの日付）・`get_windows_boot_durations`（起動・終了の時間）・`get_windows_startup`（スタートアップ項目とタスク）・`get_windows_defender`（Defender の状態と検出）。
- `get_windows_admin_guidance`: 管理者でないと読めないもの（Security ログ、sfc、DISM、エネルギー レポートなど）は、管理者で実行するコマンドを文字で示すだけです。PCミエルが自分で昇格したり実行したりすることはありません。
- 読めなかったものは 0 で埋めず、理由を出します。この PC では起動・終了の時間のログが、通常の権限では読めませんでした。

**HDCP の診断がこの PC で答えを返すようになりました。**

- 出力ごとの HDCP の ON／OFF を読みます。診断するだけで、保護の設定は変えません。HDCP の版は、この方法では分かりません。
- ドライバーが返す証明書は、Windows に入っている Microsoft のファイルから確かめたルート鍵に固定して検証します。証明書の有効期間は、そのルートに連なるものに限って見ていません（OPM の証明書は期限でなく失効リストで管理される作りで、現行のドライバーは期限切れのものを返します）。失効の状況は確認していません。画面と MCP にもその旨が出ます。
- PlayReady のハードウェア DRM の照会も読めるようになりました。

**メモリのタイミングと XMP／EXPO** は、ドライバーなしでは読めません。部品ページと MCP に「この方法では取得できません」と、項目ごとに理由を出します。

**確かめた範囲**

- 実機での試験は、RTX 5070 を 1 枚積んだ PC（NVIDIA）で行いました（2026-12-11）。HDCP の ON を読めたのは、この PC の 3 画面（HDMI 1・DisplayPort 2）です。AMD・Intel の GPU、複数の GPU、外付け GPU、MST ハブ・ドックにつないだ表示は、実機では確かめていません。
- 診断の各ツールは、この PC 1 台の実ログと照らして確かめました。ログの保持期間やイベントの種類は PC によって違うため、「見つからなかった」は「起きていない」とは限りません。

### English

Includes the changes of 0.7.1.

**Diagnostics for tracing Windows problems are added to MCP.** They read with normal privileges only, change no setting, read only when called, and always redact.

- `get_windows_crash_timeline`: application crashes and hangs, .NET exceptions, WER, bug checks, display-driver timeouts and unexpected power loss, laid on one timeline with the updates, driver installs and service failures within 15 minutes before and after. It says "near", never "caused by".
- `get_windows_reliability` (Reliability Monitor records and stability index), `get_windows_failures` (failed services and drivers, failed Windows Update, driver dates), `get_windows_boot_durations` (boot and shutdown times), `get_windows_startup` (startup items and tasks) and `get_windows_defender` (Defender state and detections).
- `get_windows_admin_guidance`: for what needs administrator rights (Security log, sfc, DISM, energy report and so on) it only shows the command to run as administrator. PC Mieru never elevates or runs it itself.
- What cannot be read is shown with its reason, never filled with 0. On the trial PC the boot and shutdown time log could not be read with normal privileges.

**The HDCP diagnosis now answers on the trial PC.**

- It reads whether HDCP is ON or OFF per output. It only diagnoses and changes no protection setting. The HDCP version cannot be told by this method.
- The certificates the driver returns are verified against a Microsoft root key that was confirmed from files shipped in Windows and is pinned. Validity dates are ignored only for chains that lead to that root (OPM certificates are managed by a revocation list rather than by expiry, and current drivers return expired ones). Revocation status is not checked. The screen and MCP say so.
- The PlayReady hardware DRM query can now be read too.

**Memory timings and XMP/EXPO** cannot be read without a driver. The parts page and MCP show "not available by this method", with the reason for each item.

**What was checked**

- The real-machine trial ran on a PC with one RTX 5070 (NVIDIA) (2026-12-11). HDCP ON was read on this PC's 3 displays (1 HDMI, 2 DisplayPort). AMD and Intel GPUs, several GPUs, external GPUs, and displays behind MST hubs or docks were not tried on real machines.
- Each diagnostic tool was checked against the real logs of this one PC. Log retention and event types differ between PCs, so "nothing found" does not always mean "did not happen".

## 0.7.1

0.7.0 の変更を含みます。

**パーツの詳細が見られるようになりました。**

- CPU・メモリ・マザーボード・GPU の詳細を、PCミエルの画面と MCP で見られます。値を読めないときは、0 で埋めずに「取得できません」と理由を出します。CPU の動く値は、その画面を開いている間だけ読みます。
- GPU の詳細（ドライバー、PCIe の世代と幅、クロック、VRAM の使用量、ファン、電力、温度など）を読めます。NVIDIA は NVML、AMD は ADLX、Intel は IGCL の公式ライブラリを使い、PCミエルがカーネルドライバーを入れたり、MSR・SMBus・物理メモリを直接読んだりすることはありません。
- 表示の保護（HDCP・PlayReady）の診断が加わりました。診断するだけで、設定は変えません。環境によっては「判定できません」と出ます。
- MCP に `get_hardware_details`・`get_display_protection`・`get_hardware_history` が加わりました。どれも読むだけで、常に伏せ字です。シリアル番号・UUID・資産タグは出しません。

**確かめた範囲**

- 実機での試験は、RTX 5070 を 1 枚積んだ PC（NVIDIA）で行いました（2026-12-10）。AMD・Intel の GPU、同じ型番の GPU を複数積んだ PC、外付け GPU、MST ハブ・ドックにつないだ表示は、実機では確かめていません。
- 手元の PC では、CPU の実効クロックなど、取り方を確かめられない値は「取得できません」と表示されます。推測した値は出しません。

### English

Includes the changes of 0.7.0.

**Parts details are added.**

- PC Mieru and MCP show details of the CPU, memory, motherboard and GPU. A value that cannot be read is shown as unavailable with the reason, never filled with 0. The live CPU values are read only while their page is open.
- GPU details (driver, PCIe generation and width, clocks, VRAM use, fan, power, temperature and more) are read through the vendor's own libraries: NVML for NVIDIA, ADLX for AMD, IGCL for Intel. PC Mieru installs no kernel driver and reads no MSR, SMBus or physical memory.
- A diagnosis of display protection (HDCP and PlayReady) is added. It only diagnoses and changes no setting. On some setups it answers "cannot tell".
- MCP gains `get_hardware_details`, `get_display_protection` and `get_hardware_history`. All only read, and always redact. They never output serial numbers, UUIDs or asset tags.

**What was checked**

- The real-machine trial ran on a PC with one RTX 5070 (NVIDIA) (2026-12-10). AMD and Intel GPUs, PCs with several GPUs of the same model, external GPUs, and displays behind MST hubs or docks were not tried on real machines.
- On the trial PC, values whose reading method could not be confirmed, such as the CPU effective clock, are shown as unavailable. No guessed value is shown.

## 0.7.0

0.6.1 の変更を含みます。

**GPU の負荷点検が加わりました。**

- 「確認」の負荷タブで、CPU・メモリに加えて GPU を選べます。GPU に負荷をかけて、安定して動くかを調べます。動いている間、この PC は遅くなります。
- 対象は NVIDIA のグラフィックスカードで、温度を NVML で読めるものです。選べるのは PC に挿さっている実物のカードで、ドライバーが作る仮想の写しは出ません。AMD の GPU と CPU 内蔵の GPU には、負荷をかけません。
- 温度で守ります。開始時に 78 °C 以上なら始めません。実行中に 83 °C に達したら止めます。温度を読めないときも、負荷をかけません。
- 長さは 30 秒・2 分・5 分から選びます。いつでも止められます。
- 結果は履歴に保存され、あとから見られます。
- 負荷を始められるのは PCミエル の窓だけです。`pcmi.exe` のコマンドからも MCP からも始められません。MCP の `get_check_history` は、保存済みの GPU の結果を `{"kind":"gpu"}` で絞って読めるようになりました（読むだけで、確認は始めません）。
- 確かめた範囲: 実機での試験は、RTX 5070 を 1 枚積んだ PC で行いました（2026-11-29）。GPU を 2 つ持つノート PC や、同じ型番のカードを複数積んだ PC は、実機では試していません。そうした構成は、試験用のデータで確かめた範囲です。

### English

Includes the changes of 0.6.1.

**A GPU load check is added.**

- The load tab of Checks offers GPU next to CPU and memory. It puts a load on the GPU to see whether it runs steadily. The PC is slower while it runs.
- It works with NVIDIA graphics cards whose temperature can be read through NVML. The cards listed are the physical ones in the PC, not virtual copies made by a driver. It does not put a load on AMD GPUs or on the GPU inside a CPU.
- Temperature guards it. It does not start at 78 °C or above, and it stops if the GPU reaches 83 °C. It also puts no load on a GPU whose temperature it cannot read.
- The length is 30 seconds, 2 minutes or 5 minutes. It can be stopped at any time.
- The result is saved in the history and can be looked at later.
- A load can be started only from the PC Mieru window, not from `pcmi.exe` and not from MCP. The MCP tool `get_check_history` now takes `{"kind":"gpu"}` to list the saved GPU results (it only reads; it never starts a check).
- What was checked: the real-machine trial ran on a PC with one RTX 5070 (2026-11-29). Laptops with two GPUs and PCs with several cards of the same model were not tried on real machines; those layouts were checked with test data only.

## 0.6.1

**MCP に `get_parts_life` が加わりました。**

- パーツぐらしの今の様子を、AI が読めます。保存があるか、パーツごとのレベル、物語の進み、冒険の状態、最後に保存した時刻、旧アプリの保存が残っているか。保存ファイルを読むだけで、窓は開かず、保存も変えません。詳しくは [MCP.md](MCP.md)。
- `get_parts_life` が保存ファイルを読んでいる最中でも、パーツぐらしの窓が保存できるように変えました。

### English

**The MCP server gets `get_parts_life`.**

- An AI can read the current state of Parts Life: whether a save exists, the level of each part, the story progress, the adventure, when it was last saved, and whether an old app's save is still there. It only reads the save file: it does not open the window and does not change the save. See [MCP.md](MCP.md).
- The Parts Life window can now save while `get_parts_life` is reading the save file.

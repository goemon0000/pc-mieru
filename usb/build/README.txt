PCMieru USB

中古の PC を売る前に、USB メモリから起動して中身の計測と検査をします。
Windows が入っていない PC でも使えます。

[まず、ここから]
・売る前に調べたい
  「まとめて検査する」を選びます。終わったら「続けて確かめる」で、画面や
  キーボードなどを自分で確かめます。
・届いた PC を確かめたい
  「この PC の中身」を開いて、出品の説明と見比べます。「まとめて検査する」で
  検査し、気になる所を「検査結果」から開きます。
・USB から起動できない
  USB が FAT32 で、直下に EFI と live のフォルダーがあるか確かめます。画面が
  乱れる時は Basic display を、映らない時は Text screen を試します。起動メニューも
  出ない時は、下の「用意」と「使える機種」を見てください。
途中で終わる時は、今の検査を終えるか中止し、「保存して終了」を選びます。
保存する物がない時や USB に保存できない時は「終了」と出ます。
まだ記録していない回答は残りません。

[用意]
32 GB 以下の USB メモリを推奨します。FAT32 にフォーマットした USB の
直下に ZIP の中身をすべて展開し、UEFI の起動メニューで USB を選びます。
フォーマットすると USB 上の既存データは消えます。exFAT / NTFS は対象外です。
第三者 UEFI CA が無効な機種では、ファームウェアの設定で有効にしてください。

[使える機種]
64bit の Intel か AMD の CPU の PC です。Windows、Linux、SteamOS、ChromeOS Flex など、
入っている OS は問いません。OS が無くても使えます。
・UEFI の PC と携帯ゲーム機: ZIP を展開した USB で起動します。
・UEFI が 32bit の PC（Atom の小型タブレットなど）: 同じ USB で起動します。
  セキュアブートは切ってください。
・UEFI の無い古い PC（レガシー BIOS）: ZIP を展開した USB では起動しません。
  pcmieru-usb.img を、イメージを書き込むソフト（Rufus の「DD イメージ」など）で
  USB に書き込んでください。この USB は上の 2 つの PC でも使えます。
・Intel の Mac: Option キーを押しながら電源を入れ、EFI Boot を選びます。
  T2 チップの Mac（2018～2020 年ごろ）は、先に macOS 復旧の「起動セキュリティ
  ユーティリティ」で外部からの起動を許可し、セキュリティを「なし」にします。
  T2 の Mac では内蔵のキーボードとトラックパッドが動かないので、USB の物をつないで
  ください。
使えない物: 32bit の CPU の PC、Apple シリコン（M1 以降）の Mac、Arm の PC、
スマートフォン。起動できても、機種によって動かない部品や測れない項目があります。

[実機で確かめた機種]
開発中の版で、起動・計測・まとめて検査・USB への保存まで動いた PC です。
・NEC PC-GN232HSA7
・TOSHIBA dynabook T642/T6GW
人が答える検査は、dynabook T642/T6GW の 1 台だけで確かめました。キーボード（Fn
キーとの組み合わせを含む）、タッチパッド、画面、スピーカーとマイク、カメラ、
SD カードの差し込み口、充電の抜き差しです。
次の物は仮想の PC でしか確かめていません。
・UEFI が 32bit の PC と、レガシー BIOS の PC での起動
・イヤホンの端子、映像の出力、ふたの開け閉め、外観の記録
・データの消去
Mac、Steam Deck などの携帯ゲーム機、ChromeOS Flex の PC では、まだ試していません。
上の一覧に無い機種で必ず動くとは言えません。

[使い方]
「まとめて検査する」を選ぶと、計測と検査をして USB に保存します。
矢印キー・Enter・Esc で操作できます。マウスとタッチパッドも使えます。
F12 で、その時の画面を画像として USB に保存します。
画面が乱れる時は、起動メニューで Basic display を選んでください。
それでも出ない時は Text screen を選ぶと、文字だけの画面で計測して保存します。

[母艦とつなぐ]
同じ LAN（有線か無線）につないだ Windows の PCミエル（母艦）から、この PC の検査を
始めて結果を取り込めます。最初の画面の「母艦とつなぐ」で「接続を始める」を
選び、出たアドレス・ポート・8 桁の番号を母艦に入れます。無線の時は「無線 LAN を使う」
で名前を選び、パスワードを入れます（この PC のキーボードが要ります）。使えるのは
WPA2 か WPA3 のパスワード方式だけで、パスワードは USB にも結果にも残しません。
動かない無線 LAN カードもあります。その時は有線でつないでください。
USB の LAN アダプターは使える場合があります。「終わる」か電源を切ると、
待ち受けも番号も消え、ネットワークを切ります。

[データの消去]
起動メニューで Erase drives を選んだ時だけ使えます。選んだドライブの中身は
すべて消え、元に戻せません。必要なデータは先に別の場所へ移してください。
画面に出る型番・容量・シリアル番号を確かめ、容量の数字を入力すると始まります。
終わるまで電源を切らず、ノート PC は電源ケーブルをつないだままにします。
大きい HDD では何時間もかかります。USB でつないだドライブは消せません。
消し方と結果は「消去記録」として USB に保存します。第三者の認証は受けていません。

[結果]
結果は USB の PCMieru/results に日時付きの名前で入ります。
・pcm-condition  計測した中身と検査の要約（JSON）
・pcm-checkup    検査ごとの細かい値（JSON）
・pcm-listing    出品用の文
・pcm-card       出品用の画像
・pcm-analysis   AI などに分析を頼む時のファイル
・pcm-screen     F12 で保存した画面の画像
・pcm-erase      消去記録（Erase drives を使った時だけ）
PC の時計のタイムゾーンは不明なため、時刻は未確認として記録します。
機器の報告値と検査の結果です。将来の動作を保証するものではありません。
Erase drives で消去を始めた時のほかは、対象 PC のディスクに書き込みません。
ネットワークを使うのは「母艦とつなぐ」で接続を始めた時だけです。その時も
渡し先は番号を入れた母艦だけで、インターネットへは送信しません。

[保存する物と、しない物]
保存する物: PC と部品の型番・容量・状態、検査の結果、確かめた人が選んだ答え、
つないだ入力機器の製品名（Bluetooth の物を除く）。
保存しない物: シリアル番号、UUID、MAC アドレス、IP アドレス、PC の名前、持ち主の
名前、Windows のキー、無線 LAN の名前とパスワード、録音した音、カメラの映像、
ドライブの中のファイルとその名前。
例外は消去記録です。どのドライブを消したか分かるように、シリアル番号の末尾 4 桁を
残します。
結果は USB に残り続けます。USB を人に渡す時は、先に PCMieru/results の中を確かめ、
要らない物を消してください。母艦に取り込んだ結果は、母艦のドキュメントの PCMieru
フォルダーに入ります。

[感想と不具合の報告]
この USB 版は試用版です。動いた機種、動かなかった機種、分かりにくい所を教えて
ください。
https://github.com/goemon0000/pc-mieru/issues
書いた内容は誰でも読めます。シリアル番号や氏名が写った写真は載せないでください。

[改変と再配布]
PCミエルのプログラムは MIT ライセンスです。自由に直して使い、配れます。商用でも
使えます。著作権の表示とライセンスの文は残してください。無保証です。
ソース: https://github.com/goemon0000/pc-mieru （USB 版は usb フォルダー）
起動に使う Debian の部品には、GPL など別のライセンスの物があります。この USB の中身を
配る時は、その条件（ソースの提供など）も守ってください。無線や音の部品を動かす
ファームウェアには、配れても改変や解析はできない物があります。部品のソース一式は、
この ZIP と同じ公開ページに置いています。ライセンスとソース一覧は
PCMieru/licenses にあります。

----------------------------------------------------------------------

Starts a used PC from a USB stick, measures what is in it and checks it.
Windows does not need to be installed.

Start here:
- I am selling this PC: choose "Run all checks". Then choose
  "Continue by hand" to check the screen, keyboard and other parts yourself.
- My PC has arrived: open "What is in this PC" and compare it with the
  listing. Choose "Run all checks", then open any item of interest in
  "Check results".
- The USB stick will not start: check that it uses FAT32 and has the EFI and
  live folders at its root. Try Basic display for a distorted picture, or
  Text screen for a blank one. If even the boot menu does not appear, read the
  notes on preparing the stick and on supported PCs below.
To finish early, finish or stop the current check, then choose
"Save and finish", or "Finish" when there is nothing left to save
or the USB stick cannot be written to.
Answers you have not recorded will be lost.

Use a FAT32 USB stick (32 GB or smaller recommended). Formatting erases
existing USB contents. Extract the entire ZIP to its root and select the
USB from the UEFI boot menu. exFAT and NTFS are unsupported. Enable the
third-party UEFI CA in firmware if required.

It works on PCs with a 64-bit Intel or AMD processor, whatever system is
installed: Windows, Linux, SteamOS, ChromeOS Flex or none.
- PCs and handheld gaming PCs with UEFI: use the stick with the extracted ZIP.
- PCs with a 32-bit UEFI (small tablets with an Atom): the same stick. Turn
  Secure Boot off.
- Old PCs without UEFI (legacy BIOS): a stick with the extracted ZIP does not
  start. Write pcmieru-usb.img to the stick with a program for images, such as
  Rufus in "DD image" mode. That stick also works on the PCs above.
- Intel Macs: hold Option while turning it on and choose EFI Boot. On a Mac
  with the T2 chip (about 2018 to 2020), first use Startup Security Utility in
  macOS Recovery to allow starting from external media and to set "No
  Security". Its own keyboard and trackpad do not work there; connect USB ones.
Unsupported: 32-bit processors, Macs with Apple silicon (M1 and later), Arm
PCs and phones. On a PC that starts, some parts may still not work or not be
measurable.

Tested on real PCs with development versions (start, measurement, all checks
and saving to the stick): NEC PC-GN232HSA7 and TOSHIBA
dynabook T642/T6GW.
The checks a person answers were tried on one real PC only, the dynabook
T642/T6GW: keyboard (with Fn combinations), touchpad, screen, speakers and
microphone, camera, SD card slot, and plugging the charger in and out.
Tested only on virtual PCs: starting with a 32-bit UEFI or a legacy BIOS; the
headphone jack, video output, lid and the record of the appearance; and
erasing drives. Not tried yet: Macs, handheld gaming PCs such as the Steam
Deck, and PCs with ChromeOS Flex. Other models are not certain to work.

The screen starts in Japanese. Choose "English" at the bottom of the first
page to change it. "Run all checks" measures the PC, checks it and saves the
results. Use the arrow keys, Enter and Esc, or a mouse or touchpad. F12 saves
a picture of the screen. If the screen looks broken, choose Basic display in
the boot menu. Text screen measures and saves without graphics.

PCMieru for Windows on another PC (the main PC) on the same local
network, wired or Wi-Fi,
can start the checks and fetch the results. Choose "Connect to the main PC"
on the first page, then "Start connection", and enter the address, the port
and the 8-digit code shown into the main PC. For Wi-Fi, choose
"Use Wi-Fi", the name of the network, and type its password on the keyboard
of this PC. Only WPA2 or WPA3 networks with a password work, and the password
is kept neither on the USB stick nor in the results. Some Wi-Fi cards do not
work; use a cable then. A USB network adapter may work. "End" or turning the PC off discards the code
and disconnects the network.

To erase a drive, choose Erase drives in the boot menu. Everything on the
drive you choose is lost and cannot be brought back, so move the data you
need first. Check the model, size and serial number on the screen and type
the size to start. Do not turn the PC off until it ends, and keep a laptop on
mains power. A large hard disk takes many hours. Drives connected by USB
cannot be erased. What was done is saved as an erasure record. It is not
certified by a third party.

Results are stored in PCMieru/results with a date and time. The PC clock's
time zone is unknown, so the clock is marked untrusted. The files contain
device-reported values and check results and do not guarantee future
operation. Nothing is written to internal disks except when you start an
erasure in Erase drives. The network is used only after you start the
connection to the main PC. Results go only to the main PC that was given the
code and are not sent to the internet.

Files in PCMieru/results:
- pcm-condition: what was measured and a summary of the checks (JSON)
- pcm-checkup: the details of each check (JSON)
- pcm-listing: the text for a sale
- pcm-card: the picture for a sale
- pcm-analysis: a file to have an AI or a person analyze
- pcm-screen: pictures of the screen saved with F12
- pcm-erase: erasure records (only when Erase drives was used)
Saved: models, sizes and condition of the PC and its parts, results of the
checks, the answers chosen by the person, and product names of connected input
devices (except Bluetooth ones).
Not saved: serial numbers, UUIDs, MAC and IP addresses, the names of the PC
and its owner, Windows keys, Wi-Fi names and passwords, recorded sound, camera
pictures and the files on the drives or their names. The exception is an erasure record: it
keeps the last 4 characters of the drive's serial number to tell which drive
was erased.
The results stay on the stick. Before you give it to someone, look into
PCMieru/results and delete what is not needed. Results fetched by the main PC
are in the PCMieru folder of its Documents.

This USB edition is a trial version. Tell us which PCs worked, which did not
and what was hard to understand:
https://github.com/goemon0000/pc-mieru/issues
Everyone can read what you write there. Do not post pictures that show serial
numbers or names.

The program of PCMieru is under the MIT License: you may change it, use it
and pass it on, also commercially, if you keep the copyright and license
notice. It comes without warranty. Source: https://github.com/goemon0000/pc-mieru
(the USB edition is in the folder "usb"). The Debian parts it starts with have
their own licenses, some of them the GPL. If you pass on the contents of this
stick, follow those too, for example by offering the source. Some firmware for
wireless and sound may be passed on but not changed or reverse engineered. The sources of
these parts are on the same release page as this ZIP. License texts and source
inventories are in PCMieru/licenses.

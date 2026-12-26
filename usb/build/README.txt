PCMieru USB

中古の PC を売る前に、USB メモリから起動して中身の計測と検査をします。
Windows が入っていない PC でも使えます。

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
PC の時計のタイムゾーンは不明なため、時刻は未確認として記録します。
機器の報告値と検査の結果です。将来の動作を保証するものではありません。
Erase drives で消去を始めた時のほかは、対象 PC のディスクに書き込みません。
ネットワークを使うのは「母艦とつなぐ」で接続を始めた時だけです。その時も
渡し先は番号を入れた母艦だけで、インターネットへは送信しません。
ライセンスとソース一覧は PCMieru/licenses にあります。

----------------------------------------------------------------------

Starts a used PC from a USB stick, measures what is in it and checks it.
Windows does not need to be installed.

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
License texts and source inventories are in PCMieru/licenses.

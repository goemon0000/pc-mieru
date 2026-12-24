PCMieru USB (UEFI x64)

中古の PC を売る前に、USB メモリから起動して中身の計測と検査をします。
Windows が入っていない PC でも使えます。

[用意]
32 GB 以下の USB メモリを推奨します。FAT32 にフォーマットした USB の
直下に ZIP の中身をすべて展開し、UEFI の起動メニューで USB を選びます。
フォーマットすると USB 上の既存データは消えます。exFAT / NTFS は対象外です。
第三者 UEFI CA が無効な機種では、ファームウェアの設定で有効にしてください。
レガシー BIOS、Arm、T2 以降の Mac は対象外です。

[使い方]
「まとめて検査する」を選ぶと、計測と検査をして USB に保存します。
矢印キー・Enter・Esc で操作できます。マウスとタッチパッドも使えます。
F12 で、その時の画面を画像として USB に保存します。
画面が乱れる時は、起動メニューで Basic display を選んでください。
それでも出ない時は Text screen を選ぶと、文字だけの画面で計測して保存します。

[結果]
結果は USB の PCMieru/results に日時付きの名前で入ります。
PC の時計のタイムゾーンは不明なため、時刻は未確認として記録します。
機器の報告値と検査の結果です。将来の動作を保証するものではありません。
対象 PC のディスクには書き込みません。結果はネットワークへ送信しません。
ライセンスとソース一覧は PCMieru/licenses にあります。

----------------------------------------------------------------------

Starts a used PC from a USB stick, measures what is in it and checks it.
Windows does not need to be installed.

Use a FAT32 USB stick (32 GB or smaller recommended). Formatting erases
existing USB contents. Extract the entire ZIP to its root and select the
USB from the UEFI boot menu. exFAT and NTFS are unsupported. Enable the
third-party UEFI CA in firmware if required. Legacy BIOS, Arm and Macs
with T2 or later are unsupported.

The screen starts in Japanese. Choose "English" at the bottom of the first
page to change it. "Run all checks" measures the PC, checks it and saves the
results. Use the arrow keys, Enter and Esc, or a mouse or touchpad. F12 saves
a picture of the screen. If the screen looks broken, choose Basic display in
the boot menu. Text screen measures and saves without graphics.

Results are stored in PCMieru/results with a date and time. The PC clock's
time zone is unknown, so the clock is marked untrusted. The files contain
device-reported values and check results and do not guarantee future
operation. Nothing is written to internal disks. Results are not transmitted.
License texts and source inventories are in PCMieru/licenses.

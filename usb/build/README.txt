PCMieru USB (UEFI x64)

32 GB 以下の USB メモリを推奨します。FAT32 にフォーマットした USB の
直下に ZIP の中身をすべて展開し、UEFI の起動メニューで USB を選びます。
フォーマットすると USB 上の既存データは消えます。exFAT / NTFS は対象外です。
第三者 UEFI CA が無効な機種では、ファームウェアの設定で有効にしてください。
レガシー BIOS、Arm、T2 以降の Mac は対象外です。

画面は今回の試作では英語です。計測後、Saved または Could not save と表示します。
Enter で電源を切ります。結果は PCMieru/results の日時付き JSON です。
PC の時計のタイムゾーンは不明なため、時刻は未確認として記録します。
機器の報告値を保存します。将来の動作を保証するものではありません。
対象 PC のディスクをマウントしません。結果はネットワークへ送信しません。
ライセンスとソース一覧は PCMieru/licenses にあります。

Use a FAT32 USB stick (32 GB or smaller recommended). Formatting erases
existing USB contents. Extract the entire ZIP to its root and select the
USB from the UEFI boot menu. exFAT and NTFS are unsupported. Enable the
third-party UEFI CA in firmware if required. Legacy BIOS, Arm and Macs
with T2 or later are unsupported.

This prototype uses English on the console. Wait for Saved or Could not
save, then press Enter to power off. A timestamped JSON result is stored
in PCMieru/results. The PC clock's time zone is unknown, so the clock
is marked untrusted. The file contains device-reported measurements and does
not guarantee future operation. Internal disks are not mounted.
Results are not transmitted. License texts and source inventories are
in PCMieru/licenses.

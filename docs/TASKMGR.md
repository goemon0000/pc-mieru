# タスク マネージャーの置き換え（Windows 11）

- 2 つのバッチ（`PCMieru-Replace-TaskManager.cmd` と `PCMieru-Restore-TaskManager.cmd`）はリポジトリの `assets/` フォルダにあり、0.7.5 から zip に入ります。それまでは、ソースのチェックアウトまたは取得したコピーを `PCMieru.exe` と同じフォルダに置いて使います。
- `PCMieru.exe` の隣の `PCMieru-Replace-TaskManager.cmd` を実行して管理者への昇格を許可します。タスクバーの右クリック、Ctrl+Shift+Esc、Ctrl+Alt+Del の「タスク マネージャー」で PC ミエルが開きます。
- PC ミエルは Windows が渡す `taskmgr.exe` のパスと `/0`〜`/9` を受け取り、プロセスページを開きます。同じインストールのウィンドウが開いている場合は前面に出します（応答していないウィンドウは対象にせず、新しく起動します）。プロセスページの「Windows タスク マネージャーを開く」から Windows 標準のものを起動できます。
- 元に戻すには `PCMieru-Restore-TaskManager.cmd` を実行します。両バッチは別の Debugger が登録済みなら値を表示して止まります。意図して上書き・削除する場合は `/force` を付けます。セキュリティ製品が IFEO の変更を警告することがあります。
- フォルダを移すと Debugger は古い場所を指すので、新しい場所で Replace を再実行してください。
- `PCMieru.exe` が消えると Ctrl+Shift+Esc で開けなくなります。Restore を管理者で実行するか、管理者のコマンド プロンプトで下のコマンドを実行してください。

# Replace Task Manager (Windows 11)

- The two batches (`PCMieru-Replace-TaskManager.cmd` and `PCMieru-Restore-TaskManager.cmd`) are in the `assets/` folder of the repository and will be in the zip from 0.7.5. Until then, run them from a source checkout or a downloaded copy placed in the same folder as `PCMieru.exe`.
- Run `PCMieru-Replace-TaskManager.cmd` beside `PCMieru.exe` and approve elevation. The taskbar context menu, Ctrl+Shift+Esc and the Task Manager entry on the Ctrl+Alt+Del screen now open PC Mieru.
- PC Mieru accepts the `taskmgr.exe` path and ignores `/0` through `/9`. It opens the Processes page or brings the existing window of this install forward (a window that is not responding is skipped and a new one is started). Use **Open Windows Task Manager** on the Processes page to launch the Windows app.
- Run `PCMieru-Restore-TaskManager.cmd` to restore Windows Task Manager. Both scripts display a third-party Debugger and stop unless you pass `/force`. Security products may warn about changes to IFEO.
- Moving this folder leaves Debugger pointing to the old location. Run Replace again from the new location.
- If `PCMieru.exe` is removed, Ctrl+Shift+Esc stops working. Run Restore as administrator or run this command in an administrator Command Prompt.

```cmd
reg delete "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe" /v Debugger /f /reg:64
```

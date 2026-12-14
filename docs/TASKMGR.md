# タスク マネージャーの置き換え（Windows 11）

- 2 つのバッチ（`PCMieru-Replace-TaskManager.cmd` と `PCMieru-Restore-TaskManager.cmd`）はリポジトリの `assets/` フォルダにあり、のちの版で zip に入れる予定です（0.7.5 では入れていません）。それまでは、ソースのチェックアウトまたは取得したコピーを `PCMieru.exe` と同じフォルダに置いて使います。
- `PCMieru.exe` の隣の `PCMieru-Replace-TaskManager.cmd` を実行して管理者への昇格を許可します。タスクバーの右クリック、Ctrl+Shift+Esc、Ctrl+Alt+Del の「タスク マネージャー」で PC ミエルが開きます。
- PC ミエルは Windows が渡す `taskmgr.exe` のパスと `/0`〜`/9` を受け取り、プロセスページを開きます。同じインストールのウィンドウが開いている場合は前面に出します（応答していないウィンドウは対象にせず、新しく起動します）。プロセスページの「Windows タスク マネージャーを開く」から Windows 標準のものを起動できます。
- 「Windows タスク マネージャーを開く」で起動した本物の Taskmgr.exe は、最初は昇格しておらず、自分を管理者権限で起動し直します。その起動も IFEO で PC ミエルに奪われるため、自身が昇格済みで、起動側の環境変数 `PCMI_TASKMGR_CHAIN` が無く、親が本物の `%SystemRoot%\System32\Taskmgr.exe`、または 20 秒以内に書かれた目印ファイル `%LOCALAPPDATA%\PCMieru\taskmgr-handoff.txt` がある場合に限り（本物は昇格を頼んですぐ終了するため、親が既にいないことが多く、ボタンが起動の直前にこの目印を書き、使うと消します）、PC ミエルは窓を開かず、昇格した自分から本物を起動して終了します（昇格済みなら本物は再起動しません）。それ以外の起動は従来どおりプロセスページを表示します。
- 元に戻すには `PCMieru-Restore-TaskManager.cmd` を実行します。両バッチは別の Debugger が登録済みなら値を表示して止まります。意図して上書き・削除する場合は `/force` を付けます。セキュリティ製品が IFEO の変更を警告することがあります。
- フォルダを移すと Debugger は古い場所を指すので、新しい場所で Replace を再実行してください。
- `PCMieru.exe` が消えると Ctrl+Shift+Esc で開けなくなります。Restore を管理者で実行するか、管理者のコマンド プロンプトで下のコマンドを実行してください。

# Replace Task Manager (Windows 11)

- The two batches (`PCMieru-Replace-TaskManager.cmd` and `PCMieru-Restore-TaskManager.cmd`) are in the `assets/` folder of the repository and are planned for the zip of a later version (not in 0.7.5). Until then, run them from a source checkout or a downloaded copy placed in the same folder as `PCMieru.exe`.
- Run `PCMieru-Replace-TaskManager.cmd` beside `PCMieru.exe` and approve elevation. The taskbar context menu, Ctrl+Shift+Esc and the Task Manager entry on the Ctrl+Alt+Del screen now open PC Mieru.
- PC Mieru accepts the `taskmgr.exe` path and ignores `/0` through `/9`. It opens the Processes page or brings the existing window of this install forward (a window that is not responding is skipped and a new one is started). Use **Open Windows Task Manager** on the Processes page to launch the Windows app.
- The real Taskmgr.exe started by **Open Windows Task Manager** is not elevated at first and relaunches itself elevated. That relaunch is hijacked by IFEO too, so only when PC Mieru is elevated, `PCMI_TASKMGR_CHAIN` is not set and either the parent is the real `%SystemRoot%\System32\Taskmgr.exe` or the marker file `%LOCALAPPDATA%\PCMieru\taskmgr-handoff.txt` was written within the last 20 seconds (the real one exits right after asking for elevation, so its parent is often already gone; the button writes the marker just before starting it and it is deleted when used), PC Mieru opens no window, starts the real Task Manager from this elevated process (which then does not relaunch) and exits. Every other launch shows the Processes page as before.
- Run `PCMieru-Restore-TaskManager.cmd` to restore Windows Task Manager. Both scripts display a third-party Debugger and stop unless you pass `/force`. Security products may warn about changes to IFEO.
- Moving this folder leaves Debugger pointing to the old location. Run Replace again from the new location.
- If `PCMieru.exe` is removed, Ctrl+Shift+Esc stops working. Run Restore as administrator or run this command in an administrator Command Prompt.

```cmd
reg delete "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe" /v Debugger /f /reg:64
```

using System.Globalization;
using PcMieru.Update.Feed;
using PcMieru.Update.Launch;
using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

/// <summary>
/// The words of the update check (DESIGN-B 3.1, 4): the first-run choice, the settings section, the status-bar notice and the reason of every refusal
/// (one string per <see cref="UpdateRefusal"/>, kept in step with the enum by a test).
///
/// Stage B step 2 review: a reason is a phrase that goes after a colon in a sentence of its own ("確認できませんでした: {reason}。" for a check that did not finish,
/// "版 {version} は入れません。理由: {reason}。いまの版はそのまま使えます。" for a release whose own rules did not hold, see <see cref="UpdateRefusals"/>), so it has no
/// full stop and says what happened in the words of the person who runs the app, not the names of the checks.
/// </summary>
internal static class UpdateStrings
{
    public static readonly StringEntry[] All =
    [
        new("gui.update.defer.pcmi", "AI アプリが pcmi を使っているため、更新を待っています。", "Waiting to update because an AI app is using pcmi."),
        new("gui.update.defer.other", "ほかの PCミエルが開いているため、更新を待っています。", "Waiting to update because another PC Mieru is open."),
        new("gui.update.defer.unknown", "PCミエルを使っているアプリを確認できなかったため、更新を待っています。", "Waiting to update because PC Mieru could not confirm which apps are using its files."),
        new("gui.update.defer.readonly", "この配置には書き込めないため、更新を通知します。", "This installation cannot be written to, so PC Mieru will only notify you about updates."),
        new("gui.update.apply.permanent", "この版の更新は入れられませんでした。PCミエルはこれまでの版のまま使えます。次の版が出たら、また自動で更新します。",
            "This version could not be installed. PC Mieru keeps working as before. The next version will be installed automatically."),
        new("gui.update.apply.waiting", "更新を入れられなかったため、しばらくしてからもう一度試します。PCミエルはこれまでの版のまま使えます。",
            "The update could not be installed. It will try again later. PC Mieru keeps working as before."),
        new("gui.update.result.committed", "{to} に更新しました。", "Updated to {to}."),
        new("gui.update.result.blocked", "{to} に入れ替えましたが起動できなかったため、自動で {from} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "PC Mieru switched to {to}, but it would not start, so it automatically went back to {from}. The version you have works as before. You can update again when a fixed version comes out."),
        // The same note for the other reasons a version is marked as not to be used: its files did not match what was expected (generation-mismatch), and any other reason blocked.json may hold.
        new("gui.update.result.blockedmismatch", "{to} に入れ替えましたが、入れ替えたファイルが想定と合わなかったため、自動で {from} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "PC Mieru switched to {to}, but the installed files did not match what was expected, so it automatically went back to {from}. The version you have works as before. You can update again when a fixed version comes out."),
        new("gui.update.result.blockedother", "{to} への入れ替えがうまくいかなかったため、自動で {from} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "The switch to {to} did not work out, so PC Mieru automatically went back to {from}. The version you have works as before. You can update again when a fixed version comes out."),
        new("gui.update.result.retry", "{to} に更新できなかったため、PCミエルを {from} に戻しました。あとでもう一度試します。このままお使いいただけます。",
            "{to} could not be installed, so PC Mieru went back to {from}. It will try again later. You can keep using PC Mieru as it is."),
        new("gui.update.stage.failed", "更新を準備できませんでした: {reason}。", "The update could not be prepared: {reason}."),

        // --- the four modes (one key per UpdateMode member: a test keeps the two in step) ---
        new("gui.update.mode.ask", "あとで選ぶ（確認しません）", "Choose later (no checks)"),
        new("gui.update.mode.automatic", "自動", "Automatic"),
        new("gui.update.mode.notify", "知らせるだけ（おすすめ）", "Notify only (recommended)"),
        new("gui.update.mode.off", "切る", "Off"),

        // --- the first-run choice ---
        new("gui.update.dialog.title", "更新の設定", "Update settings"),
        new(
            "gui.update.dialog.lead",
            "PCミエルの新しい版が出ていないか、GitHub に問い合わせてよいか選んでください。送るのはアプリの名前と版だけで、このPCの情報や測定値は送りません。GitHub にはこのPCの IP アドレスが分かります。",
            "Choose whether PC Mieru may ask GitHub if a new version is out. Only the app name and version are sent, nothing about this PC. GitHub sees this PC's IP address."),
        new(
            "gui.update.dialog.automatic",
            "新しい版を確認なしで入れ替えます。Windows の電子署名（発行元の証明）がない版も入れ替えます。",
            "Installs new versions without asking, including versions without a Windows digital signature (proof of the publisher)."),
        new(
            "gui.update.dialog.notify",
            "新しい版が出たらお知らせします。入れ替えは自動ではしません。",
            "Tells you when a new version is out. It does not install it by itself."),
        new(
            "gui.update.dialog.off",
            "更新の確認をしません。GitHub には何も問い合わせません。",
            "Never checks for updates. GitHub is not asked anything."),
        new("gui.update.dialog.ok", "決定", "Confirm"),
        new(
            "gui.update.dialog.later",
            "『決定』を押さずに閉じると、確認はせず、次の起動でもう一度お聞きします。",
            "If you close this window without choosing Confirm, nothing is checked and you will be asked again at the next start."),
        new(
            "gui.update.dialog.savefailed",
            "選んだ内容を設定ファイルに保存できませんでした。保存できるまで、確認はしません。",
            "Your choice could not be saved to the settings file. Nothing is checked until it can be saved."),

        // --- the settings section ---
        new("gui.update.section", "更新", "Updates"),
        new("gui.update.version", "いまの版", "This version"),
        new("gui.update.mode.label", "更新の確認", "Update check"),
        new("gui.update.lastcheck", "最後に確認した日時", "Last check"),
        new("gui.update.lastcheck.never", "まだ確認していません", "Not checked yet"),
        new("gui.update.placement.label", "入れ替え先", "Install folder"),
        new("gui.update.placement.canswap", "書き込めます", "Writable"),
        // Not the words of a mode: what the chosen mode is does not change here, only whether the app can put the new files in itself. 「cannotwrite」 is the one for a folder that cannot
        // be written (read-only), 「cannotswap」 for a folder that can perhaps be written but must not be swapped (an elevated app, a drive that is not fixed).
        new("gui.update.placement.cannotwrite", "この場所には書き込めないため、自動で入れ替えることはできません（{reason}）", "This folder cannot be written, so the app cannot update itself ({reason})"),
        new("gui.update.placement.cannotswap", "この場所では、自動で入れ替えることはできません（{reason}）", "The app cannot update itself in this folder ({reason})"),
        new("gui.update.placement.checking", "調べています…", "Checking…"),
        new("gui.update.placement.readonly", "読み取り専用か、書き込みの許可がありません", "it is read-only, or there is no permission to write"),
        new("gui.update.placement.elevated", "管理者として開いています", "running as administrator"),
        new("gui.update.placement.notfixeddrive", "固定ディスクではない場所にあります", "not on a fixed disk"),
        new("gui.update.placement.notntfs", "NTFS ではないドライブにあります", "on a drive that is not NTFS"),
        new("gui.update.candidate.label", "利用できる新しい版", "Available version"),
        new("gui.update.candidate.none", "なし", "none"),
        // The row "last time the update was prepared" (UpdateText.LastStageText): shown only when the last stage was made from the delta, or from the full package although the delta path was on. One reason per name
        // in StageDiagnostics.SkipReasons (a test keeps them in step). The detail the code keeps of an internal problem is for the log and is never shown here.
        new("gui.update.laststage.label", "前回の準備", "Last prepared update"),
        new("gui.update.laststage.delta", "差分（{size} MB）", "changes-only update ({size} MB)"),
        new("gui.update.laststage.full", "全体。差分を使わなかった理由: {reason}", "full package. The changes-only update was not used: {reason}"),
        new("gui.update.laststage.reason.none", "この版では使える差分が見つからなかった", "no usable changes-only update was found for this version"),
        new("gui.update.laststage.reason.notapplicable", "入っているファイルが前の版と違う", "the installed files differ from the previous version"),
        new("gui.update.laststage.reason.broken", "差分のファイルが壊れていた", "the changes-only update was damaged"),
        new("gui.update.laststage.reason.transient", "差分の準備中にファイルや回線が使えなかった", "a file or the connection could not be used while preparing the changes-only update"),
        new("gui.update.laststage.reason.internal", "差分の準備で内部の問題が起きた（記録しました）", "an internal problem occurred while preparing the changes-only update (it was logged)"),
        new("gui.update.laststage.reason.nospace", "差分の準備に必要な空きが足りなかった", "there was not enough free space to prepare the changes-only update"),
        new("gui.update.status.label", "状態", "Status"),
        new("gui.update.checknow", "今すぐ確認", "Check now"),
        new("gui.update.notes", "更新内容をブラウザーで開く", "Open the update notes in browser"),
        new("gui.update.checknow.tip", "いま GitHub に問い合わせます。「知らせるだけ」か「自動」のときだけ使えます", "Asks GitHub now. Available only when the check is set to Notify only or Automatic"),
        new("gui.update.notes.tip", "見つかった版の更新内容のページを、ブラウザーで開きます", "Opens the page about the version found, with what changed, in your browser"),

        // --- why a button is off (the line under it) ---
        new("gui.update.reason.choosemode", "上の「更新の確認」で選ぶと使えます", "Choose a mode above to use this"),
        new("gui.update.reason.notsaved", "設定を保存できないため使えません", "Not available: the setting could not be saved"),
        new("gui.update.reason.backoff", "{time} まで確認できません", "Checks resume {time}"),
        new("gui.update.reason.checking", "確認しているところです", "A check is running"),
        new("gui.update.reason.nocandidate", "新しい版が見つかっていないため、開くものがありません", "No newer version found, so there is nothing to open"),
        new("gui.update.reason.refused", "この版は入れられないため、更新内容は開けません", "This version will not be installed, so its notes cannot be opened."),
        new("gui.update.reason.notyet", "この版はまだ入れられないため、更新内容は開けません", "This version cannot be installed yet, so its notes cannot be opened."),

        // --- why 更新 is grey (the line under it; the button is always there, see UpdateText.ApplyReason). The mode, "not saved", "checking" and "read-only" sentences are the ones above and gui.update.now.readonly ---
        new("gui.update.reason.apply.notchecked", "「今すぐ確認」で新しい版を探してください", "Press Check now to look for a new version"),
        new("gui.update.reason.apply.none", "新しい版はありません", "There is no new version"),
        new("gui.update.reason.apply.downloading", "ダウンロード中です", "Downloading now"),
        new("gui.update.reason.apply.verifying", "ダウンロードした版を確かめています", "Checking the download"),
        new("gui.update.reason.apply.applying", "入れ替えています", "Switching over now"),
        new("gui.update.reason.apply.refused", "新しい版は入れられないため、更新できません", "The new version will not be installed, so there is nothing to update to"),
        new("gui.update.reason.apply.notyet", "新しい版はまだ入れられません。ファイルが揃ったら更新できます", "The new version cannot be installed yet. You can update once its files are all there"),
        new("gui.update.reason.apply.unavailable", "いまは更新を始められません", "Update cannot be started right now"),

        // --- what the status line says ---
        new("gui.update.state.checking", "確認しています…", "Checking…"),
        new("gui.update.state.ask", "まだ選んでいないため、確認しません。上の「更新の確認」で選べます。", "Nothing is checked until you choose above."),
        new("gui.update.state.off", "更新の確認は切ってあります。", "The update check is off."),
        new("gui.update.state.waiting", "確認の回数が多いと GitHub に言われたため、{time} まで確認を控えます。", "GitHub asked us to check less often, so the next check waits until {time}."),
        new("gui.update.state.otherrunning", "ほかの確認が終わるのを待っています。終わってからもう一度お試しください。", "Waiting for another check to finish. Please try again once it is done."),
        new("gui.update.state.failed", "確認できませんでした: {reason}。あとでもう一度確かめます。", "The check did not finish: {reason}. It will try again later."),
        // A check that did not finish while an earlier answer is still on file: the candidate row and the notice show that earlier version, so the line says whose information it is.
        new(
            "gui.update.state.failedcandidate",
            "今回の確認はできませんでした。以前見つかった版 {version} の情報を表示しています。",
            "The latest check failed. Showing the version {version} found earlier."),
        new(
            "gui.update.state.refused",
            "版 {version} は入れません。理由: {reason}。いまの版はそのまま使えます。",
            "Version {version} will not be installed. Reason: {reason}. The version you have works as before."),
        new(
            "gui.update.state.refusednoversion",
            "新しい版は入れません。理由: {reason}。いまの版はそのまま使えます。",
            "A newer version will not be installed. Reason: {reason}. The version you have works as before."),
        // A version that was switched to and put back (the block of this PC): said in the words of the note right after the rollback, whenever the page is opened later. One pair per reason blocked.json holds:
        // it did not start (launch-failed), its files did not match (generation-mismatch), and any other (or unreadable) reason, which says only what is certain.
        new(
            "gui.update.state.blockedtag",
            "{version} に入れ替えましたが起動できなかったため、自動で {running} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "PC Mieru switched to {version}, but it would not start, so it automatically went back to {running}. The version you have works as before. You can update again when a fixed version comes out."),
        new(
            "gui.update.state.blockedtagnoversion",
            "新しい版に入れ替えましたが起動できなかったため、自動で {running} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "PC Mieru switched to a newer version, but it would not start, so it automatically went back to {running}. The version you have works as before. You can update again when a fixed version comes out."),
        new(
            "gui.update.state.blockedtagmismatch",
            "{version} に入れ替えましたが、入れ替えたファイルが想定と合わなかったため、自動で {running} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "PC Mieru switched to {version}, but the installed files did not match what was expected, so it automatically went back to {running}. The version you have works as before. You can update again when a fixed version comes out."),
        new(
            "gui.update.state.blockedtagmismatchnoversion",
            "新しい版に入れ替えましたが、入れ替えたファイルが想定と合わなかったため、自動で {running} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "PC Mieru switched to a newer version, but the installed files did not match what was expected, so it automatically went back to {running}. The version you have works as before. You can update again when a fixed version comes out."),
        // Any other reason blocked.json may hold (or none readable): only what is certain, that the switch did not work and the earlier version was put back.
        new(
            "gui.update.state.blockedtagother",
            "{version} への入れ替えがうまくいかなかったため、自動で {running} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "The switch to {version} did not work out, so PC Mieru automatically went back to {running}. The version you have works as before. You can update again when a fixed version comes out."),
        new(
            "gui.update.state.blockedtagothernoversion",
            "新しい版への入れ替えがうまくいかなかったため、自動で {running} に戻しました。いまの版はそのまま使えます。直した版が出たら、また更新できます。",
            "The switch to a newer version did not work out, so PC Mieru automatically went back to {running}. The version you have works as before. You can update again when a fixed version comes out."),
        // A release whose files are not all uploaded yet is not a verdict on the release: it can be installed once they are.
        new(
            "gui.update.state.notready",
            "版 {version} は、公開された更新のファイルがまだ揃っていないため、いまは入れません。揃ったら更新できます。いまの版はそのまま使えます。",
            "Version {version} cannot be installed yet because the files of the update are not all there. It can be updated once they are. The version you have works as before."),
        new(
            "gui.update.state.notreadynoversion",
            "新しい版は、公開された更新のファイルがまだ揃っていないため、いまは入れません。揃ったら更新できます。いまの版はそのまま使えます。",
            "A newer version cannot be installed yet because the files of the update are not all there. It can be updated once they are. The version you have works as before."),
        new(
            "gui.update.state.candidate",
            "新しい版 {version} があります。更新内容と入手のしかたはブラウザーで開けます。",
            "Version {version} is available. Open the update notes in your browser to see what changed and how to get it."),
        new("gui.update.state.current", "最新の版です。次の確認は {time} 以降です。", "You have the newest version. The next check is after {time}."),
        new("gui.update.state.scheduled", "最初の確認は、起動の少しあとに行います。", "The first check is made a little after the app starts."),
        new("gui.update.savefailed", "更新の設定を保存できませんでした。確認はしません。", "The update setting could not be saved. Nothing is checked."),

        // --- the update button: one line per phase (DESIGN 2.1). {done} and {total} are MB (1,048,576 bytes, one decimal), {percent} a whole number ---
        new(
            "gui.update.state.downloading",
            "新しい版 {version} をダウンロードしています… {done} MB / {total} MB（{percent}%）",
            "Downloading version {version}… {done} MB of {total} MB ({percent}%)"),
        // The first moments of a download, before the first report names the size (the size is known to the library only once the download starts).
        new("gui.update.state.downloadingnosize", "新しい版 {version} をダウンロードしています…", "Downloading version {version}…"),
        new("gui.update.state.verifying", "ダウンロードした新しい版 {version} を確かめています…", "Checking the downloaded version {version}…"),
        // The delta path (WP5 3.4), chosen by the source the stage reports: only the changed files are downloaded ({size} MB, as the release declares), the unchanged ones are copied from the installed version and
        // checked, and when the delta cannot be used the same line says the whole package is being downloaded instead. When the delta path is off none of these is said (the lines above stay as they were).
        new(
            "gui.update.state.deltadownloading",
            "更新で変わったファイルだけ（約 {size} MB）をダウンロードしています…",
            "Downloading only the files this update changes (about {size} MB)…"),
        new(
            "gui.update.state.deltacopying",
            "差分を確かめ、変わっていないファイルを今の版から写しています…",
            "Checking the changes-only download and copying the unchanged files from the installed version…"),
        new(
            "gui.update.state.deltafallback",
            "差分の更新が使えなかったため、全体（約 {size} MB）をダウンロードしています。",
            "The changes-only update could not be used, so the full package (about {size} MB) is being downloaded."),
        new(
            "gui.update.state.staged",
            "新しい版 {version} の準備ができました。「更新」を押すと、PCミエルを閉じて新しい版で開き直します。",
            "Version {version} is ready. Press Update to close PC Mieru and open the new version."),
        new(
            "gui.update.state.stagedauto",
            "押さなくても、PCを 1 分さわらずにいるあいだに自動で入れ替えます。",
            "If you do not press it, PC Mieru switches over by itself after the PC has been left alone for a minute."),
        new(
            "gui.update.state.stagedelevated",
            "管理者として開いているため、自動では入れ替えません。「更新」を押すと入れ替えます。",
            "Because PC Mieru is open as administrator, it does not switch over by itself. Press Update to switch now."),
        new(
            "gui.update.state.candidatebutton",
            "新しい版 {version} があります。「更新」を押すと、ダウンロードして入れ替えます。",
            "Version {version} is available. Press Update to download it and switch over."),
        new(
            "gui.update.state.applying",
            "更新を始めます。PCミエルをいったん閉じて、新しい版で開き直します…",
            "Starting the update. PC Mieru will close and open again as the new version…"),
        new(
            "gui.update.state.cancelled",
            "ダウンロードを取り消しました。もう一度「更新」を押すと、最初からダウンロードします。",
            "The download was cancelled. Press Update again to start it from the beginning."),
        new("gui.update.apply.button", "更新", "Update"),
        new(
            "gui.update.apply.tip",
            "新しい版をダウンロードして入れ替え、PCミエルを開き直します",
            "Downloads the new version, switches over and reopens PC Mieru"),
        new("gui.update.cancel.button", "取り消し", "Cancel"),
        new("gui.update.cancel.tip", "ダウンロードを取り消します", "Cancels the download"),
        new("gui.update.progress.name", "ダウンロードの進み具合", "Download progress"),

        // --- the update button refused to start (one sentence per UpdateNowRefusal, kept in step with the enum by a test). Each says what to do, then to press Update again ---
        new(
            "gui.update.now.recording",
            "記録中のため、更新を始めませんでした。記録を止めてから、もう一度「更新」を押してください。",
            "Not started because a recording is running. Stop the recording, then press Update again."),
        new(
            "gui.update.now.uac",
            "管理者の確認（UAC）を待っている操作があるため、更新を始めませんでした。その操作が終わってから、もう一度「更新」を押してください。",
            "Not started because an action is waiting for administrator approval (UAC). Press Update again when it is finished."),
        new(
            "gui.update.now.busy",
            "点検または診断レポートの作成が動いているため、更新を始めませんでした。終わってから、もう一度「更新」を押してください。",
            "Not started because a check or a report is running. Press Update again when it is finished."),
        new(
            "gui.update.now.pcmi",
            "AI アプリが pcmi を使っているため、更新を始めませんでした。そのアプリを閉じてから、もう一度「更新」を押してください。",
            "Not started because an AI app is using pcmi. Close that app, then press Update again."),
        new(
            "gui.update.now.other",
            "ほかの PCミエルが開いているため、更新を始めませんでした。ほかの PCミエルを閉じてから、もう一度「更新」を押してください。",
            "Not started because another PC Mieru is open. Close it, then press Update again."),
        new(
            "gui.update.now.unknown",
            "PCミエルのファイルを使っているアプリを確認できなかったため、更新を始めませんでした。少し待ってから、もう一度「更新」を押してください。",
            "Not started because PC Mieru could not check which apps are using its files. Wait a moment and press Update again."),
        new(
            "gui.update.now.readonly",
            "この場所にある PCミエルには書き込めないため、ここからは更新できません。新しい版はブラウザーで入手してください。",
            "This copy of PC Mieru is in a place that cannot be written to, so it cannot update itself. Get the new version in your browser."),
        new(
            "gui.update.now.elevatednoshell",
            "管理者として開いているため、ふつうの権限で更新を始めようとしましたが、できませんでした。PCミエルを閉じて、ふつうの権限で開き直してから「更新」を押してください。管理者として開く設定がオンのときは、設定の「常に管理者で起動する」をいったんオフにしてください。",
            "PC Mieru is open as administrator and could not start the update with normal rights. Close PC Mieru, open it again without administrator rights and press Update. If it is set to always open as administrator, turn off \"Always start as administrator\" in Settings first."),
        new(
            "gui.update.now.closefailed",
            "PCミエルを閉じられなかったため、更新を始めませんでした。もう一度「更新」を押してください。",
            "PC Mieru could not close, so the update did not start. Press Update again."),
        // Two sentences the design did not list: another update step holds the lock (a check, or the timer's own hand-off, is in the middle), and the press came when nothing is ready to hand over.
        new(
            "gui.update.now.waiting",
            "ほかの更新の処理が動いているため、更新を始めませんでした。少し待ってから、もう一度「更新」を押してください。",
            "Not started because another update step is running. Wait a moment and press Update again."),
        new(
            "gui.update.now.notready",
            "更新の準備ができていないため、始めませんでした。もう一度「更新」を押してください。",
            "Not started because the update is not ready. Press Update again."),

        // The small window of the start-up apply and of the helper an elevated window starts (UpdateNowForm), and the sentences remembered when they did not update (UpdateText.UserRefusalText).
        new(
            "gui.update.state.startupapply",
            "新しい版 {version} に入れ替えています…",
            "Switching to version {version}…"),
        new(
            "gui.update.helper.waiting",
            "管理者として開いている PCミエルが閉じるのを待っています…",
            "Waiting for the PC Mieru that is open as administrator to close…"),
        new(
            "gui.update.helper.parentopen",
            "管理者として開いている PCミエルが閉じきらなかったため、更新しませんでした。PCミエルを閉じてから、もう一度「更新」を押してください。",
            "Not updated because the PC Mieru that is open as administrator did not close. Close it, then press Update again."),
        new(
            "gui.update.helper.mode",
            "更新の確認が選ばれていないため、更新を始めませんでした。設定の「更新の確認」で選んでから、もう一度「更新」を押してください。",
            "Not started because no update check is chosen. Choose one under Update check in Settings, then press Update again."),
        new(
            "gui.update.helper.nocandidate",
            "新しい版を確認できなかったため、更新を始めませんでした。しばらくしてから、もう一度「更新」を押してください。",
            "Not started because a new version could not be confirmed. Wait a while and press Update again."),
        new(
            "gui.update.helper.stagefailed",
            "新しい版をこのPCに用意できなかったため、更新を始めませんでした。しばらくしてから、もう一度「更新」を押してください。",
            "Not started because the new version could not be prepared on this PC. Wait a while and press Update again."),
        new(
            "gui.update.helper.failed",
            "更新を始める途中でうまくいかなかったため、更新しませんでした。PCミエルはこれまでの版のまま開きました。しばらくしてから、もう一度「更新」を押してください。",
            "The update could not be started, so nothing was changed. PC Mieru opened as the version it was. Wait a while and press Update again."),

        // --- the quiet notice on the status bar ---
        new("gui.update.notice", "新しい版 {version} があります。内容は設定の「更新」で開けます。", "Version {version} is available. Open its notes under Updates in Settings."),

        // --- one reason per UpdateRefusal (except None). The first group (operational) goes after 「確認できませんでした:」, the second (a release's own rules) after 「理由:」 ---
        new("gui.update.refusal.feedunreadable", "GitHub の答えを読み取れませんでした", "GitHub's answer could not be read"),
        new("gui.update.refusal.bodytoolarge", "GitHub から届いたデータが、想定より大きかったため受け取りを止めました", "The data from GitHub was larger than expected, so it was not accepted"),
        new("gui.update.refusal.redirecthostnotallowed", "GitHub が想定外の場所へ案内したため、止めました", "GitHub pointed to an unexpected address, so the request was stopped"),
        new("gui.update.refusal.redirectdowngrade", "暗号化されない通信へ案内されたため、止めました", "The request was sent to an unencrypted address, so it was stopped"),
        new("gui.update.refusal.redirecttoomany", "案内が何度も続いたため、止めました", "The request was passed on too many times, so it was stopped"),
        new("gui.update.refusal.redirectcredentials", "ユーザー名やパスワード付きの場所へ案内されたため、止めました", "The request was sent to an address with a user name or password, so it was stopped"),
        new("gui.update.refusal.redirectmissinglocation", "案内先が示されなかったため、止めました", "No address to go to was given, so the request was stopped"),
        new("gui.update.refusal.httperror", "GitHub がエラーを返しました", "GitHub returned an error"),
        new("gui.update.refusal.networkfailure", "GitHub に接続できませんでした", "Could not connect to GitHub"),
        new("gui.update.refusal.stateunavailable", "確認の記録をこのPCに書き込めません", "The record of checks cannot be written on this PC"),
        new("gui.update.refusal.anothercheckrunning", "ほかの確認が動いています", "Another check is running"),
        new("gui.update.refusal.ownversionunknown", "このアプリの版を読み取れません", "This app's own version cannot be read"),
        new("gui.update.refusal.gatemissing", "PCミエルのフォルダーに PCMieru.gate.txt（起動用のファイル）がありません", "PCMieru.gate.txt (the start file) is not in the PC Mieru folder"),
        new("gui.update.refusal.stagefailed", "新しい版をこのPCに用意できませんでした。あとでもう一度試します", "The new version could not be prepared on this PC. PC Mieru will try again later"),

        new("gui.update.refusal.draftrelease", "公開前の下書きの版です", "This version is only a draft"),
        new("gui.update.refusal.prereleaserelease", "試験的に公開された版です", "This version was published only as a trial version"),
        new("gui.update.refusal.tagnotstable", "版の名前が X.Y.Z の形ではありません", "The version name is not in the plain X.Y.Z form"),
        new("gui.update.refusal.releasepagemismatch", "公開されたページが、PCミエルの公式のページと同じだと確認できません", "The published page cannot be confirmed to be PC Mieru's official page for that version"),
        new("gui.update.refusal.blockedtag", "以前この版に入れ替えたとき、うまくいかず、自動で元の版に戻したことがあるためです", "PC Mieru switched to this version before, it did not work out, and PC Mieru went back to the earlier version automatically"),
        new("gui.update.refusal.assetmissing", "公開された更新に必要なファイルがありません", "A required file is missing from the update"),
        new("gui.update.refusal.assetduplicate", "同じ名前のファイルが、公開された更新に 2 つ以上あります", "The update has the same file more than once"),
        new("gui.update.refusal.assetnotready", "公開された更新のファイルが、まだ揃っていません", "The files of the update are not all there yet"),
        new("gui.update.refusal.asseturlmismatch", "ファイルの置き場所が、公式の場所と合いません", "A file is not stored at the official address"),
        new("gui.update.refusal.assettoolarge", "確かめるためのファイルが、決めた大きさを超えています", "A file used for verification is larger than allowed"),
        new("gui.update.refusal.hashlistline", "照合用の一覧（SHA256.txt）に、必要な行が 1 つずつ揃っていません", "The checking list (SHA256.txt) does not have exactly one line for each required file"),
        new("gui.update.refusal.digestmismatch", "ファイルの内容が、照合用の一覧と合いません", "A file does not match the checking list"),
        new("gui.update.refusal.manifesthashmismatch", "ファイルの目録（マニフェスト）が、照合用の一覧にあるものと違います", "The file list (manifest) is not the one the checking list names"),
        new("gui.update.refusal.manifestinvalid", "ファイルの目録（マニフェスト）の形式が正しくありません", "The file list (manifest) is not in a valid form"),
        new("gui.update.refusal.manifestversionmismatch", "ファイルの目録（マニフェスト）の版が、公開された版と違います", "The file list (manifest) is for another version than the one published"),
        new("gui.update.refusal.ziphashmismatch", "ダウンロードした更新のファイルが、照合用の一覧にあるものと違います", "The downloaded update file is not the one the checking list names"),
        new("gui.update.refusal.bundleinvalid", "ダウンロードした更新の中身が、ファイルの目録（マニフェスト）と合いません", "The contents of the downloaded update do not match the file list (manifest)"),
        new("gui.update.refusal.signatureinvalid", "更新に含まれるプログラムの署名が壊れています", "A program in the update has a broken signature"),
    ];
}

/// <summary>What the status line of the settings page says and in which tone. A pure function of what the controller knows, so a test needs no window.</summary>
internal readonly record struct UpdateLine(string Text, CellTone Tone, bool VersionRefused = false, bool NotYet = false);

/// <summary>The words of the update check that are built from data (a mode, a refusal, a placement, a time).</summary>
internal static class UpdateText
{
    public static string ModeName(UpdateMode mode) => Strings.Get("gui.update.mode." + mode.ToString().ToLowerInvariant());

    public static string RefusalText(UpdateRefusal reason) =>
        reason == UpdateRefusal.None ? string.Empty : Strings.Get("gui.update.refusal." + reason.ToString().ToLowerInvariant());

    /// <summary>
    /// The value of the "Install folder" row: "Writable", or that the app cannot update itself here and why. The sentence is about the folder, never about the chosen mode
    /// (the mode stays what the person chose): a folder that cannot be written says so, a folder that is only not allowed (an elevated app, a drive that is not fixed) does not.
    /// </summary>
    public static string PlacementText(Placement placement)
    {
        if (placement.CanSwap)
        {
            return Strings.Get("gui.update.placement.canswap");
        }

        var because = Fmt.Dict(("reason", Strings.Get("gui.update.placement." + placement.Kind.ToString().ToLowerInvariant())));
        return Strings.Format(placement.Kind == PlacementKind.ReadOnly ? "gui.update.placement.cannotwrite" : "gui.update.placement.cannotswap", because);
    }

    /// <summary>
    /// A moment in local time, written the way the chosen UI language writes it, not the way this thread's culture does (an English screen on a Japanese Windows must not
    /// say 「11月22日」): 「11月22日 15:44」 in Japanese and "Nov 22, 15:44" in English, with the year ("2027年1月5日 9:30", "Jan 5, 2027, 09:30") when it is not this year
    /// (<paramref name="now"/>). The patterns are written out here, so the result does not move with the person's regional settings or the Windows version.
    /// </summary>
    public static string When(DateTimeOffset moment, DateTimeOffset now)
    {
        var local = moment.ToLocalTime();
        var thisYear = local.Year == now.ToLocalTime().Year;
        var pattern = Strings.Current == Language.Ja
            ? (thisYear ? "M'月'd'日' H:mm" : "yyyy'年'M'月'd'日' H:mm")
            : (thisYear ? "MMM d, HH:mm" : "MMM d, yyyy, HH:mm");
        return local.ToString(pattern, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The end of the wait that GitHub asked for, when one is in force at <paramref name="now"/>: the one this run was told, or the one the state file remembers (which
    /// is not believed when it is further away than <see cref="UpdateSchedule.MaxBackoff"/>, as the schedule does not believe it).
    /// </summary>
    public static DateTimeOffset? BackoffEnd(UpdateCheck? last, UpdateStatus status, DateTimeOffset now)
    {
        DateTimeOffset? end = null;
        if (last is { Kind: UpdateCheckKind.Waiting, WaitUntil: { } held } && held > now)
        {
            end = held;
        }

        if (status.BackoffUntilUtc is { } until && until > now && until - now <= UpdateSchedule.MaxBackoff && (end is null || until > end))
        {
            end = until;
        }

        return end;
    }

    /// <summary>
    /// The one line that says where the check stands. <paramref name="allowed"/> is false when the mode would allow a check but this run does not
    /// (a choice that could not be saved). Order: a check in progress, the mode (Ask, Off), a wait GitHub asked for, the last answer (another check running,
    /// a failure, a release that was refused), a candidate, the last check. A failure that judged no release leaves a remembered candidate on file (the candidate row
    /// and the notice show it), and the line says the newest thing: that the check did not finish, and that what is shown is from an earlier check. No tone here is <see cref="CellTone.Accent"/>: it is link blue,
    /// and nothing in this line can be clicked.
    /// </summary>
    public static UpdateLine Describe(UpdateMode mode, bool allowed, bool checking, UpdateCheck? last, UpdateStatus status, AppVersion running, DateTimeOffset now, UpdateView? view = null)
    {
        var phase = view?.Phase ?? UpdatePhase.Idle;
        switch (phase)
        {
            case UpdatePhase.Applying:
                return new UpdateLine(Strings.Get("gui.update.state.applying"), CellTone.Normal);
            case UpdatePhase.Downloading:
                return new UpdateLine(Downloading(view!.Value), CellTone.Normal);
            case UpdatePhase.Verifying:
                return new UpdateLine(Verifying(view!.Value), CellTone.Normal);
        }

        if (checking)
        {
            return new UpdateLine(Strings.Get("gui.update.state.checking"), CellTone.Normal);
        }

        if (mode == UpdateMode.Ask)
        {
            return new UpdateLine(Strings.Get("gui.update.state.ask"), CellTone.Dim);
        }

        if (mode == UpdateMode.Off)
        {
            return new UpdateLine(Strings.Get("gui.update.state.off"), CellTone.Dim);
        }

        if (!allowed)
        {
            return new UpdateLine(Strings.Get("gui.update.savefailed"), CellTone.Warning);
        }

        // A cancel is said until the person does something else; a stage on disk is the one thing to act on (a failed check beside it does not take its place).
        if (view is { Cancelled: true })
        {
            return new UpdateLine(Strings.Get("gui.update.state.cancelled"), CellTone.Normal);
        }

        if (view is { Phase: UpdatePhase.Staged })
        {
            var ready = Strings.Format("gui.update.state.staged", Fmt.Dict(("version", VersionOf(view.Value))));
            var more = view.Value.Elevated ? "gui.update.state.stagedelevated" : view.Value.AutoSwap ? "gui.update.state.stagedauto" : null;
            return new UpdateLine(more is null ? ready : Sentences(ready, Strings.Get(more)), CellTone.Normal);
        }

        if (BackoffEnd(last, status, now) is { } until)
        {
            return new UpdateLine(Strings.Format("gui.update.state.waiting", Fmt.Dict(("time", When(until, now)))), CellTone.Dim);
        }

        if (last is { Kind: UpdateCheckKind.Refused })
        {
            return Refused(last.Refusal, last.RefusedVersion, EarlierCandidate(status, running), running, status.BlockedReason);
        }

        var button = view is { ButtonAvailable: true };
        if (last is { Kind: UpdateCheckKind.Candidate, Version: { } found } && found > running)
        {
            return Candidate(found, button);
        }

        if (status.LastRefusal is not UpdateRefusal.None and not UpdateRefusal.AnotherCheckRunning)
        {
            return Refused(status.LastRefusal, status.RefusedVersion, EarlierCandidate(status, running), running, status.BlockedReason);
        }

        if (status.CandidateVersion is { } stored && stored > running)
        {
            return Candidate(stored, button);
        }

        if (status.LastCheckUtc is { } checkedAt)
        {
            var next = checkedAt + UpdateSchedule.Interval;
            return new UpdateLine(Strings.Format("gui.update.state.current", Fmt.Dict(("time", When(next > now ? next : now, now)))), CellTone.Normal);
        }

        return new UpdateLine(Strings.Get("gui.update.state.scheduled"), CellTone.Dim);
    }

    /// <summary>
    /// Why 「今すぐ確認」 is off, as the short line under it; empty when it is on. Ask and Off: choose a mode; a choice that could not be saved; a wait GitHub asked for
    /// (until when); a check already running.
    /// </summary>
    public static string CheckNowReason(UpdateMode mode, bool allowed, bool checking, UpdateCheck? last, UpdateStatus status, DateTimeOffset now)
    {
        if (mode is UpdateMode.Ask or UpdateMode.Off)
        {
            return Strings.Get("gui.update.reason.choosemode");
        }

        if (!allowed)
        {
            return Strings.Get("gui.update.reason.notsaved");
        }

        if (BackoffEnd(last, status, now) is { } until)
        {
            return Strings.Format("gui.update.reason.backoff", Fmt.Dict(("time", When(until, now))));
        }

        return checking ? Strings.Get("gui.update.reason.checking") : string.Empty;
    }

    /// <summary>The line for a download, its verification or a swap in progress (null in any other phase); shared by the lines under 今すぐ確認 and 更新.</summary>
    public static string? PhaseReason(UpdatePhase phase) => phase switch
    {
        UpdatePhase.Applying => Strings.Get("gui.update.reason.apply.applying"),
        UpdatePhase.Downloading => Strings.Get("gui.update.reason.apply.downloading"),
        UpdatePhase.Verifying => Strings.Get("gui.update.reason.apply.verifying"),
        _ => null,
    };

    /// <summary>
    /// Why 更新 is grey, as the short line under it (and in its tooltip); empty exactly when it is on (<paramref name="enabled"/>); <paramref name="now"/> lets it name the end of a wait GitHub asked for. The button is always there, so the line is never empty while it is grey.
    /// Order: the mode (Ask, Off: nothing is checked, same words as 今すぐ確認), a choice that could not be saved, a run in progress (applying, downloading, checking the download, a check), nothing on offer
    /// (a release that was refused, a check that found nothing, no usable answer yet), an install that cannot be swapped, and last a candidate that is there but the button is still not on offer.
    /// </summary>
    public static string ApplyReason(bool enabled, UpdateMode mode, bool allowed, bool checking, UpdateCheck? last, UpdateStatus status, UpdateView view, bool hasOffer, bool cannotSwap, bool versionRefused, DateTimeOffset? now = null, bool notYet = false)
    {
        if (enabled)
        {
            return string.Empty;
        }

        if (mode is UpdateMode.Ask or UpdateMode.Off)
        {
            return Strings.Get("gui.update.reason.choosemode");
        }

        if (!allowed)
        {
            return Strings.Get("gui.update.reason.notsaved");
        }

        switch (view.Phase)
        {
            case UpdatePhase.Applying:
                return Strings.Get("gui.update.reason.apply.applying");
            case UpdatePhase.Downloading:
                return Strings.Get("gui.update.reason.apply.downloading");
            case UpdatePhase.Verifying:
                return Strings.Get("gui.update.reason.apply.verifying");
            case UpdatePhase.Checking:
                return Strings.Get("gui.update.reason.checking");
        }

        if (checking)
        {
            return Strings.Get("gui.update.reason.checking");
        }

        if (!hasOffer)
        {
            if (versionRefused)
            {
                return Strings.Get(notYet ? "gui.update.reason.apply.notyet" : "gui.update.reason.apply.refused");
            }

            // During a wait GitHub asked for, pressing 今すぐ確認 is not the way out, so the line says until when nothing can be checked (the same words as under that button).
            if (now is { } at && BackoffEnd(last, status, at) is { } until)
            {
                return Strings.Format("gui.update.reason.backoff", Fmt.Dict(("time", When(until, at))));
            }

            // "Nothing newer" is said only when a check really answered so; a check that failed, or none yet, says to press the button.
            var answeredNone = last is { Kind: UpdateCheckKind.NoCandidate, Fetched: true }
                || (last is not { Kind: UpdateCheckKind.Refused } && status.LastCheckUtc is not null && status.LastRefusal == UpdateRefusal.None);
            return Strings.Get(answeredNone ? "gui.update.reason.apply.none" : "gui.update.reason.apply.notchecked");
        }

        return Strings.Get(cannotSwap ? "gui.update.now.readonly" : "gui.update.reason.apply.unavailable");
    }

    /// <summary>
    /// Why 「更新内容をブラウザーで開く」 is off; empty when it is on. A check that judged a release and refused it (<see cref="UpdateLine.VersionRefused"/>) says so (the version was found, but it
    /// will not be installed, so its notes are not offered); otherwise there is no newer version to open the notes of.
    /// </summary>
    public static string NotesReason(bool hasCandidate, bool versionRefused = false, bool notYet = false) =>
        hasCandidate ? string.Empty : Strings.Get(versionRefused ? (notYet ? "gui.update.reason.notyet" : "gui.update.reason.refused") : "gui.update.reason.nocandidate");

    /// <summary>The newer version that an earlier check found and the state file still holds (what the candidate row and the notice show); null when there is none.</summary>
    private static AppVersion? EarlierCandidate(UpdateStatus status, AppVersion running) =>
        status.CandidateVersion is { } stored && stored > running ? stored : null;

    private static UpdateLine Refused(UpdateRefusal reason, AppVersion? version, AppVersion? earlier, AppVersion running, string? blockedReason)
    {
        if (reason == UpdateRefusal.AnotherCheckRunning)
        {
            return new UpdateLine(Strings.Get("gui.update.state.otherrunning"), CellTone.Dim);
        }

        if (reason == UpdateRefusal.BlockedTag)
        {
            var told = version is { } blocked
                ? Strings.Format(BlockedKey(blockedReason, withVersion: true), Fmt.Dict(("version", blocked.ToString()), ("running", running.ToString())))
                : Strings.Format(BlockedKey(blockedReason, withVersion: false), Fmt.Dict(("running", running.ToString())));
            return new UpdateLine(told, CellTone.Warning, VersionRefused: true);
        }

        // Files that are not all uploaded yet say nothing against the release itself: it can be installed once they are.
        if (reason == UpdateRefusal.AssetNotReady)
        {
            var wait = version is { } pending
                ? Strings.Format("gui.update.state.notready", Fmt.Dict(("version", pending.ToString())))
                : Strings.Get("gui.update.state.notreadynoversion");
            return new UpdateLine(wait, CellTone.Warning, VersionRefused: true, NotYet: true);
        }

        var because = Fmt.Dict(("reason", RefusalText(reason)));
        if (UpdateRefusals.JudgedARelease(reason))
        {
            var line = version is { } v
                ? Strings.Format("gui.update.state.refused", Fmt.Dict(("version", v.ToString()), ("reason", RefusalText(reason))))
                : Strings.Format("gui.update.state.refusednoversion", because);
            return new UpdateLine(line, CellTone.Warning, VersionRefused: true);
        }

        // A check that did not finish: with an earlier answer on file the page still shows that version (candidate row, notes, notice), so the line says the information is the earlier one.
        return earlier is { } found
            ? new UpdateLine(Strings.Format("gui.update.state.failedcandidate", Fmt.Dict(("version", found.ToString()))), CellTone.Warning)
            : new UpdateLine(Strings.Format("gui.update.state.failed", because), CellTone.Warning);
    }

    /// <summary>The sentence for a version that was switched to and put back, by the tag blocked.json holds for it (null or unknown: only what is certain).</summary>
    internal static string BlockedKey(string? blockedReason, bool withVersion) => (blockedReason, withVersion) switch
    {
        (TxTag.LaunchFailed, true) => "gui.update.state.blockedtag",
        (TxTag.LaunchFailed, false) => "gui.update.state.blockedtagnoversion",
        (TxTag.GenerationMismatch, true) => "gui.update.state.blockedtagmismatch",
        (TxTag.GenerationMismatch, false) => "gui.update.state.blockedtagmismatchnoversion",
        (_, true) => "gui.update.state.blockedtagother",
        (_, false) => "gui.update.state.blockedtagothernoversion",
    };

    private static UpdateLine Candidate(AppVersion version, bool button = false) =>
        new(Strings.Format(button ? "gui.update.state.candidatebutton" : "gui.update.state.candidate", Fmt.Dict(("version", version.ToString()))), CellTone.Normal);

    private static string VersionOf(UpdateView view) => view.Version?.ToString() ?? string.Empty;

    /// <summary>Two sentences one after the other: Japanese runs them together, English puts a space between.</summary>
    private static string Sentences(string first, string second) => Strings.Current == Language.Ja ? first + second : first + " " + second;

    /// <summary>"MB" as Explorer counts it: 1,048,576 bytes, one decimal, a point (never the machine's separator).</summary>
    public static string Megabytes(long bytes) => (Math.Max(0, bytes) / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The size in the delta sentences: as <see cref="Megabytes"/>, but any size above 0 and under 0.1 MB (under 104,858 bytes; the upper part of that range, from 52,429, would otherwise round up to "0.1") says "&lt;0.1", so a small delta neither reads as nothing nor as exactly 0.1.</summary>
    internal static string DeltaSize(long bytes) => bytes > 0 && bytes < 104858 ? "<0.1" : Megabytes(bytes);

    /// <summary>The share done as a whole number between 0 and 100 (the size is always known once the first report came; 0 before).</summary>
    public static int Percent(long bytes, long total) => total <= 0 ? 0 : (int)Math.Clamp(bytes * 100 / total, 0, 100);

    /// <summary>The check line: the delta's own (it checks the delta zip and copies the unchanged files) while the stage reports the delta, the plain one otherwise. The page and the helper window both use it.</summary>
    internal static string Verifying(UpdateView view) =>
        view.Source == StageSource.Delta
            ? Strings.Get("gui.update.state.deltacopying")
            : Strings.Format("gui.update.state.verifying", Fmt.Dict(("version", VersionOf(view))));

    /// <summary>
    /// The download line. Without a size yet, the plain "downloading" line. With one: the delta download names only what is downloaded (the size, no done/percent: the bar shows the progress), a download that
    /// fell back from the delta says so with the size of the whole package, and any other keeps the line it always had.
    /// </summary>
    internal static string Downloading(UpdateView view)
    {
        if (view.Total <= 0)
        {
            return Strings.Format("gui.update.state.downloadingnosize", Fmt.Dict(("version", VersionOf(view))));
        }

        if (view.Source == StageSource.Delta)
        {
            return Strings.Format("gui.update.state.deltadownloading", Fmt.Dict(("size", DeltaSize(view.Total))));
        }

        if (view.FellBack)
        {
            return Strings.Format("gui.update.state.deltafallback", Fmt.Dict(("size", DeltaSize(view.Total))));
        }

        return Strings.Format(
            "gui.update.state.downloading",
            Fmt.Dict(("version", VersionOf(view)), ("done", Megabytes(view.Bytes)), ("total", Megabytes(view.Total)), ("percent", Percent(view.Bytes, view.Total).ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// The value of the settings row 「前回の準備」: how the last stage got its files, from the diagnostics in <paramref name="status"/> (<see cref="StageDiagnostics"/>). A delta stage says it and what it downloaded
    /// (only when the size is known); a full stage says why the delta was not used (only when a reason was written, that is, when the delta path was on). Null (no row) otherwise, for a state that has never
    /// staged, one whose record was cleared by a stage made with the delta path off, or one that holds a word that is not ours. The row follows the record alone, never the delta switch: a record left by a stage
    /// made with the switch on is shown until a stage that succeeds with it off clears it. The detail kept for the log is never part of it.
    /// </summary>
    internal static string? LastStageText(UpdateStatus status)
    {
        if (status.LastStageSource == StageDiagnostics.Delta && status.LastStageDeltaBytes is > 0 and var bytes)
        {
            return Strings.Format("gui.update.laststage.delta", Fmt.Dict(("size", DeltaSize(bytes))));
        }

        if (status.LastStageSource == StageDiagnostics.Full && status.LastDeltaSkip is { } skip && StageDiagnostics.SkipReasons.Contains(skip, StringComparer.Ordinal))
        {
            var because = Fmt.Dict(("reason", Strings.Get("gui.update.laststage.reason." + skip.ToLowerInvariant())));
            return Strings.Format("gui.update.laststage.full", because);
        }

        return null;
    }

    /// <summary>
    /// The sentence for what the helper or the start-up apply remembered (<see cref="UserUpdateRefusal.Reason"/>): the name of an <see cref="UpdateNowRefusal"/> (the same sentence as the button's), of an
    /// <see cref="ApplyRefusal"/> (the runner's own), or one of <see cref="UpdateNowReasons"/>; anything else is the general failure.
    /// </summary>
    public static string UserRefusalText(string reason)
    {
        if (Enum.TryParse<UpdateNowRefusal>(reason, out var now) && Enum.IsDefined(now) && now.ToString() == reason)
        {
            return NowRefusalText(now);
        }

        if (Enum.TryParse<ApplyRefusal>(reason, out var apply) && Enum.IsDefined(apply) && apply.ToString() == reason)
        {
            return Strings.Current == Language.Ja ? ApplyAnswer.Ja(apply) : ApplyAnswer.En(apply);
        }

        return reason switch
        {
            UpdateNowReasons.ParentOpen => Strings.Get("gui.update.helper.parentopen"),
            UpdateNowReasons.Mode => Strings.Get("gui.update.helper.mode"),
            UpdateNowReasons.NoCandidate => Strings.Get("gui.update.helper.nocandidate"),
            UpdateNowReasons.StageFailed => Strings.Get("gui.update.helper.stagefailed"),
            _ => Strings.Get("gui.update.helper.failed"),
        };
    }

    /// <summary>The sentence that says why the update button did not start; <see cref="UpdateNowRefusal.Permanent"/> is the one the hand-off already had.</summary>
    public static string NowRefusalText(UpdateNowRefusal refusal) =>
        refusal == UpdateNowRefusal.Permanent ? Strings.Get("gui.update.apply.permanent") : Strings.Get("gui.update.now." + refusal.ToString().ToLowerInvariant());
}

/// <summary>What the update button adds to the status line (see <see cref="UpdateText.Describe"/>): the phase and its numbers, and the facts that choose a sentence.</summary>
/// <param name="Phase">Where the controller stands.</param>
/// <param name="Bytes">Downloading: how much has arrived.</param>
/// <param name="Total">Downloading: the size the release declares (0 until the first report).</param>
/// <param name="Version">The version being downloaded, checked or staged.</param>
/// <param name="ButtonAvailable">The update button is on offer (a candidate that this install can take): the candidate sentence then says to press it.</param>
/// <param name="Cancelled">The person cancelled the download and has not done anything since.</param>
/// <param name="AutoSwap">Automatic and not elevated: the idle timer will switch over by itself (an extra sentence after "ready").</param>
/// <param name="Elevated">This window is open as administrator: it never switches over by itself.</param>
/// <param name="Source">Downloading, Verifying: where the files of this run come from (<see cref="StageSource.Full"/> unless the stage reported the delta path).</param>
/// <param name="FellBack">Downloading: the delta path was tried in this run and the stage went on to the full package.</param>
internal readonly record struct UpdateView(
    UpdatePhase Phase = UpdatePhase.Idle,
    long Bytes = 0,
    long Total = 0,
    AppVersion? Version = null,
    bool ButtonAvailable = false,
    bool Cancelled = false,
    bool AutoSwap = false,
    bool Elevated = false,
    StageSource Source = StageSource.Full,
    bool FellBack = false);

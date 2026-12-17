namespace PcMieru.Gui;

/// <summary>
/// Every word of the checks page, ja and en side by side (DESIGN-A §7, §14). The Checks library gives IDs and codes, never text: a label for
/// each item ID, reason, note, outcome, evidence code, failure code and unit is here. The IDs are written out one by one on purpose (no loop
/// over the registry): a registry entry that is added without a label must make the coverage test fail, not get a label made for it.
/// Keys are "gui.chk.*" (the tabs and the buttons) plus "gui.nav.checks".
/// </summary>
internal static class CheckStrings
{
    /// <summary>The key of the label of a check item ID.</summary>
    public const string ItemPrefix = "gui.chk.item.";

    /// <summary>
    /// The unit of a temperature written inside a sentence: no-break space, degree sign, "C". The no-break space keeps the number with its unit
    /// (a Label draws with GDI, which breaks at a plain space: "83" at the end of a line, "°C" at the start of the next). Nothing in the text can keep
    /// "°" with "C": GDI breaks between them (the GPU intro wrapped as "83 °" / "C.") and ignores every joiner tried (the word joiner U+2060 is drawn
    /// as a box; U+FEFF, U+200D and U+034F change nothing; ℃ is broken off its number as well). So a sentence with a temperature is kept off the
    /// wrap instead: the GPU intro puts the limits on a line of their own (gui.chk.load.intro.join), and a test checks that line against the narrowest window.
    /// </summary>
    internal const string Celsius = "\u00A0\u00B0C";

    private static StringEntry Item(string id, string ja, string en) => new(ItemPrefix + id, ja, en);

    private static readonly StringEntry[] Frame =
    [
        new("gui.nav.checks", "点検", "Checks"),
        new("gui.chk.tab.system", "システム", "System"),
        new("gui.chk.tab.load", "負荷", "Load"),
        new("gui.chk.tab.storage", "記憶媒体", "Storage"),
        new("gui.chk.tab.record", "テストの記録", "Recording"),
        new("gui.chk.tab.history", "履歴", "History"),

        new("gui.chk.start", "点検する", "Check now"),
        new("gui.chk.stop", "止める", "Stop"),
        new("gui.chk.busy", "別の点検（{kind}）が動いています。終わるまで始められません", "Another check ({kind}) is running. It cannot start until that one ends"),
        new("gui.chk.table.name", "点検の結果", "Check results"),
        new("gui.chk.col.item", "項目", "Item"),
        new("gui.chk.col.verdict", "判定", "Verdict"),
        new("gui.chk.col.value", "値", "Value"),
        new("gui.chk.col.evidence", "根拠", "Evidence"),
        new("gui.chk.ranat", "{time} に実行（{seconds} 秒）", "Ran at {time} ({seconds} s)"),
        new("gui.chk.info.tip", "参考: 判定には使わない、観測した値です", "Info: an observed value that is not judged"),
        // The counts are the verdict words with a number; a count of zero is not written (a run that stopped before it had a row reads "Overall: Not measured", not "... Not measured 0 / Info 0").
        new("gui.chk.summary", "総合: {verdict}（{counts}）", "Overall: {verdict} ({counts})"),
        new("gui.chk.summary.none", "総合: {verdict}", "Overall: {verdict}"),
        new("gui.chk.nothing", "表示する項目がありません", "There are no items to show"),

        new("gui.chk.sys.intro", "この PC の構成、ドライブ、イベントログを調べて、項目ごとに判定します。負荷はかけません。", "Looks at this PC's configuration, drives and event logs and judges each item. It puts no load on the PC."),

        new("gui.chk.load.intro", "CPU またはメモリに負荷をかけて、安定して動くかを調べます。動いている間、この PC は遅くなります。", "Puts a load on the CPU or the memory to see whether it runs steadily. The PC is slower while it runs."),
        new("gui.chk.load.start", "負荷をかける", "Start load"),
        new("gui.chk.load.kind", "対象", "Target"),
        new("gui.chk.load.duration", "時間", "Duration"),
        new("gui.chk.load.dur.30", "30 秒", "30 s"),
        new("gui.chk.load.dur.120", "2 分", "2 min"),
        new("gui.chk.load.dur.300", "5 分", "5 min"),
        new("gui.chk.load.elapsed", "{elapsed} / {total}", "{elapsed} / {total}"),
        new("gui.chk.load.rate", "いまの速さ: {rate}", "Current rate: {rate}"),
        new("gui.chk.load.stage.collecting", "準備しています", "Preparing"),
        new("gui.chk.load.stage.judging", "判定しています", "Judging"),
        new("gui.chk.load.stage.saving", "結果を保存しています", "Saving the result"),
        new("gui.chk.load.stage.done", "終わりました", "Finished"),
        new("gui.chk.load.stage.unknown", "処理しています", "Working"),
        new("gui.chk.load.intro.gpu", "CPU・メモリ・GPU のどれかに負荷をかけて、安定して動くかを調べます。動いている間、この PC は遅くなります。", "Puts a load on the CPU, the memory or the GPU to see whether it runs steadily. The PC is slower while it runs."),
        new("gui.chk.load.stage.gpu_collecting", "取得中", "Reading"),
        new("gui.chk.load.stage.stopping", "停止中", "Stopping"),
        new("gui.chk.gpu.caption", "試験する GPU", "GPU to test"),
        new("gui.chk.gpu.listing", "GPU を探しています", "Looking for GPUs"),
        new("gui.chk.gpu.choose", "試験する GPU を選ぶと、負荷をかけられます。", "Choose a GPU to enable Start load."),
        // The temperatures are the engine's (GpuTemperaturePolicy: refused at 78 C, stopped at 83 C); the Checks library gives no text, so they are written here.
        new("gui.chk.load.intro.gpu.limits", $"開始時に 78{Celsius} 以上なら始めず、実行中に 83{Celsius} に達したら止めます。", $"It does not start at 78{Celsius} or above, and stops if the GPU reaches 83{Celsius}."),
        // The limits are a line of their own: one run-on paragraph wrapped anywhere, and at the default window it broke between "°" and "C".
        new("gui.chk.load.intro.join", "{first}\n{second}", "{first}\n{second}"),
        new("gui.chk.gpu.stopnote", "GPU の故障とは限りません。冷え方を確かめ、温度が下がってから試し直してください。", "This does not necessarily mean the GPU is faulty. Check its cooling and try again once it has cooled down."),
        new("gui.chk.state.notstarted", "開始しませんでした", "Not started"),
        // A GPU row that was cut short by a stop but still shows a number: the number is kept, and the cell says what it is not (a count, or a score that was not judged).
        new("gui.chk.value.partial.count", "{value}（途中までの確認）", "{value} (checked only until the stop)"),
        new("gui.chk.value.partial.judged", "{value}（途中で止まったため判定なし）", "{value} (not judged: the run stopped early)"),
        // The rate already ends in the unit ("795 Giter/s"); the bracket says what one Giter/s is, in the words of the results legend below (gui.chk.evf.giters).
        new("gui.chk.load.rate.giters", "計算の速さ {rate}（1 Giter/秒 = 1 秒に 10 億回）", "Rate {rate} (1 Giter/s = one billion iterations per second)"),
        new("gui.chk.evf.giters", "1 Giter/秒 = 1 秒に 10 億回の繰り返し計算", "1 Giter/s = one billion iterations per second"),

        new("gui.chk.sto.intro", "ディスクの状態と、前回の点検からの増え方を調べます。増減は前回の記録との差です。", "Reads the state of each disk and how its counters changed since the last check. A change is the difference from the previous record."),
        new("gui.chk.sto.denied", "通常の権限では読めなかったディスクがあります", "Some disks could not be read with normal rights"),
        new("gui.chk.sto.elevate", "管理者で読み直す", "Read again as administrator"),
        new("gui.chk.sto.elevate.tip", "管理者の許可を求めて、読めなかったディスクをもう一度調べます。新しい点検として保存します", "Asks for administrator permission and reads the disks that were denied. It is saved as a new check"),

        new("gui.chk.hist.reload", "読み直す", "Reload"),
        new("gui.chk.hist.loading", "履歴を読み込んでいます…", "Loading the history…"),
        new("gui.chk.hist.empty", "点検の履歴はまだありません", "There is no check history yet"),
        new("gui.chk.hist.count", "{count} 件", "{count} entries"),
        new("gui.chk.hist.pick", "一覧から選ぶと、保存した値を表示します", "Select an entry to see the values that were saved"),
        new("gui.chk.hist.opening", "保存した値を読み込んでいます…", "Opening the saved values…"),
        new("gui.chk.hist.notfound", "この履歴は見つかりません（消えたか、移されました）", "This entry cannot be found (it was removed or moved)"),
        new("gui.chk.hist.unreadable", "この履歴は開けません: {reason}", "This entry cannot be opened: {reason}"),
        new("gui.chk.hist.folderfail", "履歴の置き場を開けませんでした: {error}", "The history folder could not be opened: {error}"),
        new("gui.chk.hist.col.when", "日時", "Date"),
        new("gui.chk.hist.col.kind", "種類", "Kind"),
        new("gui.chk.hist.col.verdict", "判定", "Verdict"),
        new("gui.chk.hist.col.outcome", "実行結果", "Result"),
        new("gui.chk.hist.list.name", "点検の履歴", "Check history"),

        new("gui.chk.close.title", "点検が動いています", "A check is running"),
        new("gui.chk.close.message", "点検が動いています。止めて閉じますか", "A check is running. Stop it and close?"),
        new("gui.chk.close.yes", "止めて閉じる", "Stop and close"),
        new("gui.chk.close.stopping", "停止しています。終わり次第閉じます", "Stopping. The window closes as soon as it is done"),
    ];

    private static readonly StringEntry[] Words =
    [
        new("gui.chk.verdict.ok", "OK", "OK"),
        new("gui.chk.verdict.caution", "注意", "Caution"),
        new("gui.chk.verdict.check", "要確認", "Needs review"),
        new("gui.chk.verdict.unavailable", "測れず", "Not measured"),
        new("gui.chk.verdict.info", "参考", "Info"),

        new("gui.chk.kind.system", "システム", "System"),
        new("gui.chk.kind.cpu", "CPU", "CPU"),
        new("gui.chk.kind.memory", "メモリ", "Memory"),
        new("gui.chk.kind.storage", "記憶媒体", "Storage"),
        new("gui.chk.kind.gpu", "GPU", "GPU"),

        new("gui.chk.outcome.completed", "完了", "Completed"),
        new("gui.chk.outcome.stopped", "停止", "Stopped"),
        new("gui.chk.outcome.failed", "失敗", "Failed"),

        new("gui.chk.state.notrun", "未実行", "Not run yet"),
        new("gui.chk.state.running", "実行中", "Running"),
        new("gui.chk.state.stopping", "停止待ち（結果を保存しています）", "Stopping (saving the result)"),
        new("gui.chk.state.completed", "完了しました", "Completed"),
        new("gui.chk.state.stopped", "停止しました", "Stopped"),
        new("gui.chk.state.failed", "失敗しました: {reason}", "Failed: {reason}"),
        new("gui.chk.state.detail", "{text}（{detail}）", "{text} ({detail})"),
        new("gui.chk.previous", "前回の結果", "Previous result"),
        new("gui.chk.state.savefailed", "結果を保存できませんでした: {reason}", "The result could not be saved: {reason}"),

        new("gui.chk.reason.unsupported", "この PC では読めません", "Not supported on this PC"),
        new("gui.chk.reason.denied", "権限がなく読めません", "Access denied"),
        new("gui.chk.reason.timeout", "時間内に答えがありません", "Timed out"),
        new("gui.chk.reason.error", "読み取りに失敗しました", "Read error"),
        new("gui.chk.reason.partial", "一部しか測れていません", "Only partly measured"),

        new("gui.chk.fail.inspection_failed", "点検の材料を集められませんでした", "The inputs of the check could not be collected"),
        new("gui.chk.fail.result_invalid", "結果が決まりに合わず、空の結果にしました", "The result did not pass validation and was replaced by an empty one"),
        new("gui.chk.fail.internal_error", "内部でエラーが起きました", "An internal error occurred"),
        new("gui.chk.fail.gpu_compute_failed", "GPU の計算を最後まで行えませんでした", "The GPU computation could not be carried through"),
        new("gui.chk.fail.unknown", "原因は分かりません", "The cause is not known"),

        new("gui.chk.savefail.invalid_result", "結果が検証を通らず、保存しませんでした", "The result did not pass validation and was not saved"),
        new("gui.chk.savefail.already_exists", "同じ結果のファイルが既にあります", "A file of the same result already exists"),
        new("gui.chk.savefail.access_denied", "保存先に書く権限がありません", "No permission to write to the folder"),
        new("gui.chk.savefail.disk_full", "保存先の空きが足りません", "The disk is full"),
        new("gui.chk.savefail.io_error", "保存先に書けませんでした", "The folder could not be written"),
        new("gui.chk.savefail.unknown", "原因は分かりません", "The cause is not known"),

        new("gui.chk.warn.history_unreadable", "読めない履歴が {count} 件あります", "{count} history file(s) could not be read"),
        new("gui.chk.warn.history_future_format", "新しい版が書いた履歴が {count} 件あります（この版では開けません）", "{count} file(s) were written by a newer version and cannot be opened here"),
        new("gui.chk.warn.history_quarantined", "壊れた履歴 {count} 件を別名に退避しました", "{count} damaged file(s) were set aside"),
        new("gui.chk.warn.history_quarantine_failed", "壊れた履歴 {count} 件を退避できませんでした", "{count} damaged file(s) could not be set aside"),
        new("gui.chk.warn.history_locked", "ほかが使っていて読めない履歴が {count} 件あります", "{count} file(s) are in use by another process and could not be read"),
        new("gui.chk.warn.history_access_denied", "権限がなく読めない履歴が {count} 件あります", "{count} file(s) could not be read for lack of permission"),
        new("gui.chk.warn.history_read_failed", "読み取りに失敗した履歴が {count} 件あります", "{count} file(s) failed to be read"),
        new("gui.chk.warn.unknown", "履歴の読み取りで注意があります（{code}、{count} 件）", "The history reported a warning ({code}, {count})"),

        new("gui.chk.warnone.history_unreadable", "ファイルが壊れているか、内容が決まりに合いません", "The file is damaged or does not match the format"),
        new("gui.chk.warnone.history_future_format", "新しい版が書いたため、この版では開けません", "It was written by a newer version, which this one cannot open"),
        new("gui.chk.warnone.history_quarantined", "壊れていたため、別名に退避しました", "It was damaged and was set aside"),
        new("gui.chk.warnone.history_quarantine_failed", "壊れていますが、退避もできませんでした", "It is damaged and could not be set aside"),
        new("gui.chk.warnone.history_locked", "ほかが使っていて読めません", "It is in use by another process"),
        new("gui.chk.warnone.history_access_denied", "権限がなく読めません", "There is no permission to read it"),
        new("gui.chk.warnone.history_read_failed", "読み取りに失敗しました", "Reading it failed"),
        new("gui.chk.warnone.unknown", "原因は分かりません", "The cause is not known"),

        new("gui.chk.subject.cpu", "論理プロセッサー {n}", "Logical processor {n}"),
        new("gui.chk.subject.disk", "ディスク {n}", "Disk {n}"),
        new("gui.chk.subject.gpu", "GPU {n}", "GPU {n}"),
        new("gui.chk.subject.pagefile", "ページファイル {n}", "Page file {n}"),
        new("gui.chk.subject.ram", "メモリ {n}", "Memory module {n}"),
        new("gui.chk.subject.volume", "ボリューム {n}", "Volume {n}"),
        new("gui.chk.subject.model", "{subject}  {model}", "{subject}  {model}"),

        new("gui.chk.text.healthy", "正常", "Healthy"),
        new("gui.chk.text.warning", "警告", "Warning"),
        new("gui.chk.text.critical", "危険", "Critical"),
        new("gui.chk.text.within", "しきい値の内側", "Within the threshold"),
        new("gui.chk.text.past_breach", "過去に超過", "Breached in the past"),
        new("gui.chk.text.current_breach", "いま超過", "Breached now"),
        new("gui.chk.bool.true", "はい", "Yes"),
        new("gui.chk.bool.false", "いいえ", "No"),
        new("gui.chk.os.value", "{name} {version}（ビルド {build}）", "{name} {version} (build {build})"),

        new("gui.chk.unit.count", "{value}", "{value}"),
        new("gui.chk.unit.s", "{value} 秒", "{value} s"),
        new("gui.chk.unit.mhz", "{value} MHz", "{value} MHz"),
        new("gui.chk.unit.mts", "{value} MT/s", "{value} MT/s"),
        new("gui.chk.unit.d", "{value} 日", "{value} d"),
        new("gui.chk.unit.code", "{value}", "{value}"),
        new("gui.chk.unit.chunks", "{value} チャンク/秒", "{value} chunks/s"),
        new("gui.chk.unit.giters", "{value} Giter/秒", "{value} Giter/s"),
        new("gui.chk.unit.percent", "{value} %", "{value} %"),
        new("gui.chk.unit.w", "{value} W", "{value} W"),
        new("gui.chk.unit.mibs", "{value} MiB/s", "{value} MiB/s"),
        new("gui.chk.unit.celsius", "{value} ℃", "{value}" + Celsius),
        new("gui.chk.unit.bits", "{value}", "{value}"),
        new("gui.chk.unit.h", "{value} 時間", "{value} h"),
        new("gui.chk.unit.nvme", "{value} 単位（{size}）", "{value} units ({size})"),
        new("gui.chk.unit.nvmeplain", "{value} 単位", "{value} units"),
        new("gui.chk.unit.raw", "{value}", "{value}"),
        new("gui.chk.unit.b", "{value}", "{value}"),

        new("gui.chk.note.cpu.temperature_not_measured", "CPU の温度は測っていません（温度を読むドライバを入れていないため）", "CPU temperature is not measured (no sensor driver is installed)"),
        new("gui.chk.note.memory.borrowed_region_only", "借りた範囲だけを調べています。メモリ全体の検査ではありません", "Only the borrowed range was checked, not all of the memory"),
        new("gui.chk.note.memory.pressure", "空きメモリが減ったため、途中で止めました", "Stopped early because free memory fell"),
        new("gui.chk.note.memory.status_unreadable", "メモリの空き状況を読み取れなくなったため、途中で止めました（操作による停止ではありません）", "Stopped early because the free memory could not be read any more (not stopped by you)"),
        new("gui.chk.note.storage.baseline_read_failed", "前回の記録を読めなかったため、前回からの増減は比べていません", "The previous record could not be read, so the change since the previous check was not compared"),
        new("gui.chk.note.storage.legacy_import_abandoned", "旧版（パーツぐらし）の記録は信頼できず、取り込みませんでした。この版の記録から比べます", "The records of the older version could not be trusted and were not imported. Changes are compared from this version's own records"),
        new("gui.chk.note.gpu.shutdown_unconfirmed", "GPU の終了を確認できませんでした", "The GPU could not be confirmed to have stopped"),
        new("gui.chk.note.unknown", "この版が知らない注記です: {code}", "A note this version does not know: {code}"),
    ];

    private static readonly StringEntry[] Evidence =
    [
        new("gui.chk.ev.baseline_inventory_incomplete", "ディスクの一覧が揃わず、前回とは比べていません", "The disk list was incomplete, so nothing was compared"),
        new("gui.chk.ev.baseline_first", "初めての記録で、比べる前回がありません", "First reading: there is no earlier one to compare with"),
        new("gui.chk.ev.baseline_no_identity", "ディスクを見分ける情報がなく、前回とは比べられません", "The disk could not be identified, so it cannot be compared"),
        new("gui.chk.ev.baseline_duplicate", "見分けのつかない同じディスクが複数あり、比べられません", "Several identical-looking disks; cannot compare"),
        new("gui.chk.ev.baseline_device_changed", "前回とは別のディスクのため、比べていません", "A different disk than last time, so nothing was compared"),
        new("gui.chk.ev.baseline_counter_reset", "カウンターが戻っていたため、比べていません", "The counters went back, so nothing was compared"),
        new("gui.chk.ev.baseline_clock", "時計が戻っていたため、比べていません", "The clock went back, so nothing was compared"),
        new("gui.chk.ev.baseline_concurrent", "ほかの点検と同時に動いたため、比べていません", "Another check ran at the same time, so nothing was compared"),
        new("gui.chk.ev.baseline_missing_counter", "前回の記録にこの数がなく、比べていません", "The previous record has no such counter"),
        new("gui.chk.ev.baseline_read_failed", "前回の記録を読めず、比べていません", "The previous record could not be read, so nothing was compared"),
        new("gui.chk.ev.baseline_legacy_refused", "旧版の記録は使えず、比べていません", "The record of the older version cannot be used"),
        new("gui.chk.ev.counter_increased", "前回より増えています", "Increased since last time"),
        new("gui.chk.ev.counter_decreased", "前回より減っています", "Decreased since last time"),
        new("gui.chk.ev.new_bits", "新しく立った警告ビットがあります", "New warning bits are set"),
        new("gui.chk.ev.likely_cable", "ケーブルや差し込みが原因のことが多い値です", "Often caused by the cable or its connection"),
        new("gui.chk.ev.mixed_capacity", "容量の違うメモリが混ざっています", "Modules of different capacities are mixed"),
        new("gui.chk.ev.below_rated", "定格より遅い速度で動いています", "Running slower than rated"),
        new("gui.chk.ev.above_rated", "定格より速い速度で動いています（オーバークロック）", "Running faster than rated (overclocked)"),
        new("gui.chk.ev.disabled_code22", "デバイスは無効にされています（コード 22）。故障ではありません", "The device is disabled (code 22). It is not a fault"),
        new("gui.chk.ev.device_error", "デバイスがエラーを報告しています", "The device reports an error"),
        new("gui.chk.ev.too_short", "測定が短いため、安定度は目安です", "The run was short, so the steadiness is only a guide"),
        new("gui.chk.ev.pin_unknown", "スレッドを固定できず、プロセッサーごとの比較は目安です", "Threads could not be pinned, so the per-processor comparison is only a guide"),
        new("gui.chk.ev.pattern_mismatch", "書いた値と読み戻した値が合いませんでした", "A value read back differs from the value written"),
        new("gui.chk.ev.compute_mismatch", "計算の結果が期待と違いました", "A calculation gave a result that was not expected"),
        new("gui.chk.ev.past_threshold_breach", "過去にしきい値を超えたことがあります", "A threshold was breached in the past"),
        new("gui.chk.ev.current_threshold_breach", "いま、しきい値を超えています", "A threshold is breached now"),
        new("gui.chk.ev.temp_over_critical_before", "過去に危険な温度を超えたことがあります", "Went over the critical temperature before"),
        new("gui.chk.ev.media_errors_in_log", "エラーログにメディアエラーの記録があります", "The error log holds media errors"),
        new("gui.chk.ev.gpu_target_unavailable", "対象の GPU が見つからず、負荷をかけていません。GPU とドライバーが有効なことを確かめてから、試し直してください。", "No suitable GPU was found, so no load was applied. Make sure the GPU and its driver are enabled, then try again."),
        new("gui.chk.ev.gpu_target_mismatch", "対象の GPU を一つに特定できず、負荷をかけていません。GPU を選び直して、試し直してください。", "The GPU could not be identified with certainty, so no load was applied. Choose the GPU again and try once more."),
        new("gui.chk.ev.gpu_start_hot", $"開始前の温度が 78{Celsius} 以上だったため、負荷をかけていません。温度が下がってから試し直してください。", $"The GPU was at 78{Celsius} or more before the start, so no load was applied. Try again once it has cooled down."),
        new("gui.chk.ev.gpu_thermal_stop", $"温度の上限（83{Celsius}）に達したため止めました", $"Stopped at the temperature limit (83{Celsius})"),
        // The temperature code is on two rows of the result: a run that was stopped for it (value "no") and a start that was refused for it (no value). Each says what to do.
        new("gui.chk.ev.gpu_temperature_unavailable", "GPU の温度を読めなくなったため、安全のため負荷を止めました。ドライバーの状態を確かめて、試し直してください。", "The GPU temperature could no longer be read, so the load was stopped for safety. Check the graphics driver and try again."),
        new("gui.chk.ev.gpu_temperature_unavailable_start", "GPU の温度を読めなかったため、負荷をかけていません。ドライバーの状態を確かめて、試し直してください。", "The GPU temperature could not be read, so no load was applied. Check the graphics driver and try again."),
        new("gui.chk.ev.gpu_device_lost", "GPU のデバイスが失われた、またはリセットされました", "The GPU device was lost or reset"),
        new("gui.chk.ev.gpu_device_timeout", "GPU が期限内に応答しませんでした", "The GPU did not answer in time"),

        new("gui.chk.evf.change", "{before} → {after}（{delta}）", "{before} → {after} ({delta})"),
        new("gui.chk.evf.since", "{value} から", "since {value}"),
        new("gui.chk.evf.total", "全体 {value}", "of {value}"),
        new("gui.chk.evf.disk", "{value}", "{value}"),
        new("gui.chk.evf.effclass", "効率クラス {value}", "Efficiency class {value}"),
        new("gui.chk.evf.cv", "ばらつき {value}", "Variation {value}"),
        new("gui.chk.evf.steadiness", "クロックの安定度 {value}", "Clock steadiness {value}"),
        new("gui.chk.evf.warntemp", "警告温度で {value} 分", "{value} min at warning temperature"),
        new("gui.chk.evf.crittemp", "危険温度で {value} 分", "{value} min at critical temperature"),
        new("gui.chk.evf.mediaerrors", "最近のメディアエラー {value}", "Recent media errors {value}"),
        new("gui.chk.evf.entries", "最近のログ {value} 件", "Recent log entries {value}"),
        new("gui.chk.evf.capacities", "容量: {value}", "Capacities: {value}"),
        new("gui.chk.evf.newbits", "新しいビット {value}", "New bits {value}"),
        new("gui.chk.evf.join", "{first} ・ {second}", "{first} · {second}"),
    ];

    private static readonly StringEntry[] SystemItems =
    [
        Item("system.os.version", "Windows の版", "Windows version"),
        Item("system.os.uptime", "起動してからの時間", "Time since start-up"),
        Item("system.cpu.model", "CPU", "CPU"),
        Item("system.cpu.cores", "CPU の物理コア数", "CPU physical cores"),
        Item("system.cpu.logical", "CPU の論理プロセッサー数", "CPU logical processors"),
        Item("system.cpu.rated_clock", "CPU の定格クロック", "CPU rated clock"),
        Item("system.memory.modules", "メモリの搭載枚数", "Memory modules installed"),
        Item("system.memory.capacity", "メモリの容量", "Memory capacity"),
        Item("system.memory.rated_speed", "メモリの定格速度", "Memory rated speed"),
        Item("system.memory.configured_speed", "メモリの設定速度", "Memory configured speed"),
        Item("system.gpu.adapters", "GPU の数", "Number of GPUs"),
        Item("system.gpu.model", "GPU", "GPU"),
        Item("system.gpu.driver_version", "GPU ドライバーの版", "GPU driver version"),
        Item("system.gpu.driver_age", "GPU ドライバーの古さ", "GPU driver age"),
        Item("system.gpu.device_status", "GPU の状態コード", "GPU status code"),
        Item("system.gpu.generic_driver", "汎用ドライバーで動作", "Running on a generic driver"),
        Item("system.storage.devices", "ディスクの数", "Number of disks"),
        Item("system.storage.health", "ディスクの健康", "Disk health"),
        Item("system.storage.free", "ボリュームの空き", "Volume free space"),
        Item("system.pagefile.count", "ページファイルの数", "Number of page files"),
        Item("system.pagefile.automatic", "ページファイルを自動管理", "Page file managed automatically"),
        Item("system.pagefile.allocated", "ページファイルの割り当て", "Page file allocated"),
        Item("system.pagefile.current", "ページファイルの使用量", "Page file in use"),
        Item("system.pagefile.peak", "ページファイルのピーク", "Page file peak"),
        Item("system.eventlog.whea7d", "WHEA エラー（7 日）", "WHEA errors (7 days)"),
        Item("system.eventlog.whea_warning7d", "WHEA 警告（7 日）", "WHEA warnings (7 days)"),
        Item("system.eventlog.disk7d", "disk のエラー（7 日）", "disk errors (7 days)"),
        Item("system.eventlog.disk_warning7d", "disk の警告（7 日）", "disk warnings (7 days)"),
        Item("system.eventlog.ntfs7d", "ntfs のエラー（7 日）", "ntfs errors (7 days)"),
        Item("system.eventlog.ntfs_warning7d", "ntfs の警告（7 日）", "ntfs warnings (7 days)"),
        Item("system.eventlog.stornvme7d", "stornvme のエラー（7 日）", "stornvme errors (7 days)"),
        Item("system.eventlog.stornvme_warning7d", "stornvme の警告（7 日）", "stornvme warnings (7 days)"),
        Item("system.eventlog.volmgr7d", "volmgr のエラー（7 日）", "volmgr errors (7 days)"),
        Item("system.eventlog.volmgr_warning7d", "volmgr の警告（7 日）", "volmgr warnings (7 days)"),
        Item("system.eventlog.kp41_7d", "予期しない電源断 Kernel-Power 41（7 日）", "Unexpected power loss, Kernel-Power 41 (7 days)"),
    ];

    private static readonly StringEntry[] LoadItems =
    [
        Item("cpu.duration", "実行した時間", "Time it ran"),
        Item("cpu.chunks", "こなした計算の数", "Calculations done"),
        Item("cpu.compute_errors", "計算の誤り", "Calculation errors"),
        Item("cpu.throughput", "計算の速さ", "Calculation rate"),
        Item("cpu.steadiness", "速さの安定度", "Steadiness of the rate"),
        Item("cpu.variation", "速さのばらつき", "Variation of the rate"),
        Item("cpu.logical_throughput", "プロセッサーごとの速さ", "Rate per processor"),
        Item("cpu.peer_ratio", "ほかのプロセッサーとの比", "Ratio to the other processors"),
        Item("cpu.effective_clock", "実際のクロック", "Effective clock"),
        Item("cpu.utilization", "CPU 使用率", "CPU utilisation"),
        Item("cpu.package_power", "CPU の消費電力", "CPU package power"),

        Item("memory.duration", "実行した時間", "Time it ran"),
        Item("memory.total", "搭載メモリ", "Installed memory"),
        Item("memory.available_at_start", "開始時の空き", "Free at the start"),
        Item("memory.borrowed", "借りた量", "Borrowed"),
        Item("memory.passes", "往復の回数", "Passes"),
        Item("memory.verified", "確かめた量", "Verified"),
        Item("memory.mismatches", "書き込みと読み戻しの不一致", "Write and read-back mismatches"),
        Item("memory.write_rate", "書き込みの速さ", "Write rate"),
        Item("memory.verify_rate", "読み戻しの速さ", "Read-back rate"),

        Item("gpu.safety", "安全に最後まで動いたか", "Ran safely to the end"),
        Item("gpu.adapter", "試験した GPU", "GPU tested"),
        Item("gpu.duration", "実行した時間", "Time it ran"),
        Item("gpu.batches", "こなした計算のまとまり", "Batches done"),
        Item("gpu.checked_values", "答え合わせをした値の数", "Values checked"),
        Item("gpu.compute_errors", "計算の誤り", "Calculation errors"),
        Item("gpu.start_temperature", "開始時の GPU 温度", "GPU temperature at the start"),
        Item("gpu.peak_temperature", "GPU 温度の最高値", "Peak GPU temperature"),
        Item("gpu.throughput", "計算の速さ", "Calculation rate"),
        Item("gpu.steadiness", "速さの安定度", "Steadiness of the rate"),
        Item("gpu.variation", "速さのばらつき", "Variation of the rate"),
    ];

    private static readonly StringEntry[] StorageItems =
    [
        Item("storage.devices", "ディスクの数", "Number of disks"),
        Item("storage.health", "健康", "Health"),
        Item("storage.capacity", "容量", "Capacity"),
        Item("storage.temperature", "温度", "Temperature"),
        Item("storage.nvme.critical_warning", "NVMe の警告ビット", "NVMe critical warning bits"),
        Item("storage.nvme.available_spare", "NVMe の予備領域", "NVMe available spare"),
        Item("storage.nvme.spare_threshold", "NVMe の予備領域のしきい値", "NVMe spare threshold"),
        Item("storage.nvme.percentage_used", "NVMe の寿命消費", "NVMe life used"),
        Item("storage.nvme.media_errors", "NVMe のメディアエラー", "NVMe media errors"),
        Item("storage.nvme.error_log_entries", "NVMe のエラーログ件数", "NVMe error log entries"),
        Item("storage.nvme.unsafe_shutdowns", "NVMe の不意の電源断", "NVMe unsafe shutdowns"),
        Item("storage.nvme.power_cycles", "NVMe の電源の入り切り", "NVMe power cycles"),
        Item("storage.nvme.power_on_hours", "NVMe の通電時間", "NVMe power-on hours"),
        Item("storage.nvme.data_units_written", "NVMe の書き込み量", "NVMe data written"),
        Item("storage.ata.predict_failure", "故障の予告", "Failure prediction"),
        Item("storage.ata.threshold_status", "属性のしきい値の状態", "Attribute threshold status"),
        Item("storage.ata.5", "再配置されたセクター数（ATA 5）", "Reallocated sectors (ATA 5)"),
        Item("storage.ata.187", "訂正できなかったエラー数（ATA 187）", "Reported uncorrectable errors (ATA 187)"),
        Item("storage.ata.196", "再配置イベント数（ATA 196）", "Reallocation events (ATA 196)"),
        Item("storage.ata.197", "保留中のセクター数（ATA 197）", "Pending sectors (ATA 197)"),
        Item("storage.ata.198", "オフラインで訂正できないセクター数（ATA 198）", "Offline uncorrectable sectors (ATA 198)"),
        Item("storage.ata.199", "UDMA CRC エラー数（ATA 199）", "UDMA CRC errors (ATA 199)"),
        Item("storage.ata.9", "通電カウンター（機種固有の単位）（ATA 9）", "Power-on counter, vendor units (ATA 9)"),
    ];

    private static readonly StringEntry[] DeltaItems =
    [
        Item("storage.nvme.critical_warning.delta", "警告ビットの変化", "Change in warning bits"),
        Item("storage.nvme.available_spare.delta", "予備領域の変化", "Change in available spare"),
        Item("storage.nvme.percentage_used.delta", "寿命消費の変化", "Change in life used"),
        Item("storage.nvme.media_errors.delta", "メディアエラーの増減", "Change in media errors"),
        Item("storage.nvme.error_log_entries.delta", "エラーログ件数の増減", "Change in error log entries"),
        Item("storage.nvme.unsafe_shutdowns.delta", "不意の電源断の増減", "Change in unsafe shutdowns"),
        Item("storage.nvme.power_on_hours.delta", "通電時間の増減", "Change in power-on hours"),
        Item("storage.nvme.data_units_written.delta", "書き込み量の増減", "Change in data written"),
        Item("storage.ata.5.delta", "再配置されたセクター数の増減", "Change in reallocated sectors"),
        Item("storage.ata.187.delta", "訂正できなかったエラー数の増減", "Change in uncorrectable errors"),
        Item("storage.ata.196.delta", "再配置イベント数の増減", "Change in reallocation events"),
        Item("storage.ata.197.delta", "保留中のセクター数の増減", "Change in pending sectors"),
        Item("storage.ata.198.delta", "オフラインで訂正できないセクター数の増減", "Change in offline uncorrectable sectors"),
        Item("storage.ata.199.delta", "UDMA CRC エラー数の増減", "Change in UDMA CRC errors"),
        Item("storage.ata.9.delta", "通電カウンターの増減", "Change in power-on counter"),
    ];

    public static readonly StringEntry[] All =
    [
        .. Frame,
        .. Words,
        .. Evidence,
        .. SystemItems,
        .. LoadItems,
        .. StorageItems,
        .. DeltaItems,
    ];
}


namespace PcMieru.Core.Karte;

/// <summary>The words of the monthly table. No line here says what a value means for the life of a part.</summary>
public static class KarteStrings
{
    public static void Register() => Strings.Register(All);

    public static readonly StringEntry[] All =
    [
        // Short, because the table has ten columns: with longer headers the headers alone are wider than a usual window. That temperature and fan are the values at the
        // moment of recording is said under the table (report.karte.moment), and "wear estimate" is the word of the other screens for the same value.
        new("report.karte.col.month", "月", "Month"),
        new("report.karte.col.part", "部品", "Part"),
        new("report.karte.col.grown", "書き込み（前の月との差）", "Written since last month"),
        new("report.karte.col.total", "累計", "Total"),
        new("report.karte.col.hours", "使用時間", "Hours on"),
        new("report.karte.col.used", "消耗の目安", "Wear est."),
        new("report.karte.col.spare", "予備領域", "Spare"),
        new("report.karte.col.warning", "警告", "Warning"),
        new("report.karte.col.temperature", "温度", "Temp."),
        new("report.karte.col.fan", "GPU ファン", "GPU fan"),

        new("report.karte.nameless", "型番を測れず", "model not measured"),
        new("report.karte.first", "最初の記録", "first record"),
        new("report.karte.since", "{value}（{date} から）", "{value} (since {date})"),
        new("report.karte.warned", "あり", "reported"),
        new("report.karte.row.norecord", "記録なし", "no record"),
        new("report.karte.row.absent", "この部品は記録に無い", "not in the records"),
        new("report.karte.row.notread", "部品の一覧を測れず", "list of parts not measured"),

        new("report.karte.empty", "まだ記録がありません。", "There are no records yet."),
        new("report.karte.one", "記録が 1 件だけなので、変化はまだ出せません。", "There is only one record, so no change can be shown yet."),
        new("report.karte.oneMonth", "記録が 1 か月分だけなので、月ごとの変化はまだ出せません。",
            "There are records from only one month, so no change from month to month can be shown yet."),
        new("report.karte.clock", "時計が正しくなかった記録を表から除きました: {count} 件", "Records left out because their clock was wrong: {count}"),
        new("report.karte.drop", "{part}: {month} の記録で、増えるだけの値が減っていたため、そこから別の行にしました（{items}）。別のドライブに替わった、値が初期化された、PC の時計が変わった、のどれかは分かりません。",
            "{part}: in the record of {month}, a value that only grows had gone down, so a new line starts there ({items}). Whether the drive was replaced, its values were reset or the PC clock was changed is not known."),
        new("report.karte.drop.item", "{counter} {from} → {to}", "{counter} {from} → {to}"),
        new("report.karte.counter.poweronhours", "使用時間", "power-on hours"),
        new("report.karte.counter.datawritten", "書き込みの累計", "total written"),
        new("report.karte.counter.powercycles", "電源を入れた回数", "power cycles"),
        new("report.karte.estimate", "同じ型番が複数あるため、どの記録がどのドライブの物かは推定です。記録に製造番号は入れていません。",
            "The same model appears more than once, so which record belongs to which drive is an estimate. The records hold no serial numbers."),
        new("report.karte.moment", "各月の最後の記録の値です。温度とファンは記録した時の値で、月の平均ではありません。",
            "The values are from the last record of each month. Temperature and fan are the values at the moment of recording, not averages."),
        new("report.karte.fans", "読めるファンは GPU のファンだけです。CPU とケースのファンは読んでいません。",
            "GPU fans are the only fans the app can read. CPU and case fans are not read."),

        new("report.karte.saved", "{time} の記録を保存しました。", "The record of {time} was saved."),
        new("report.karte.notsaved", "記録を保存できませんでした: {reason}", "The record was not saved: {reason}"),
        new("report.karte.fail.access_denied", "保存先に書く権限がありません", "no permission to write to the folder"),
        new("report.karte.fail.disk_full", "保存先の空きが足りません", "the disk is full"),
        new("report.karte.fail.io_error", "保存先に書けませんでした", "the folder could not be written"),
        new("report.karte.fail.measure", "値を読み取れませんでした", "the values could not be read"),
        new("report.karte.fail.other", "測った値が記録の形に合いませんでした", "the values did not fit the form of a record"),
        new("report.karte.folder", "記録の置き場を開けませんでした。", "The folder of the records could not be opened."),
        new("report.karte.sample", "見本のデータは記録しません。", "Sample data is not recorded."),

        new("report.karte.warn.history_unreadable", "壊れていて読めない記録: {count} 件", "Records that are damaged and could not be read: {count}"),
        new("report.karte.warn.history_future_format", "新しい版が書いた記録（この版では読めません）: {count} 件", "Records written by a newer version, which this one cannot read: {count}"),
        new("report.karte.warn.history_quarantined", "壊れた記録を別名に退避しました: {count} 件", "Damaged records that were set aside: {count}"),
        new("report.karte.warn.history_quarantine_failed", "壊れた記録を退避できませんでした: {count} 件", "Damaged records that could not be set aside: {count}"),
        new("report.karte.warn.history_locked", "ほかが使っていて読めない記録: {count} 件", "Records in use by another process: {count}"),
        new("report.karte.warn.history_access_denied", "権限がなく読めない記録: {count} 件", "Records that could not be read for lack of permission: {count}"),
        new("report.karte.warn.history_read_failed", "読み取りに失敗した記録: {count} 件", "Records that failed to be read: {count}"),
        new("report.karte.warn.older", "多すぎるため読んでいない古い記録: {count} 件", "Older records that were not read because there are too many: {count}")
    ];
}

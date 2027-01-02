namespace PcMieru.Gui;

internal static class ResalePageStrings
{
    public static readonly StringEntry[] All =
    [
        new("gui.nav.resale", "中古販売", "Resale summary"),
        new("gui.resale.thisPc", "この PC", "This PC"),
        new("gui.resale.open", "USB の結果を開く…", "Open USB result…"),
        new("gui.resale.other", "別の PC で測った結果", "Result measured on another PC"),
        new("gui.resale.unknown", "機種不明", "Unknown machine"),
        new("gui.resale.purchase", "購入", "Purchase"),
        new("gui.resale.condition", "状態", "Condition"),
        new("gui.resale.included", "付属品など", "What's included"),
        new("gui.resale.clear", "記入を消す", "Clear what I wrote"),
        new("gui.resale.clearAsk", "この計測結果について記入した内容をすべて消しますか？", "Clear all your notes for this measurement?"),
        new("gui.resale.draft", "説明文の下書き", "Listing draft"),
        new("gui.resale.short", "短い版", "Short"),
        new("gui.resale.detailed", "詳しい版", "Detailed"),
        new("gui.resale.unfilled", "まだ書いていない欄", "Not filled in yet"),
        new("gui.resale.saveText", "テキストで保存", "Save as text"),
        new("gui.resale.saveMeasurement", "計測結果を保存 (.json)", "Save measurement (.json)"),
        new("gui.resale.purchaseDate", "yyyy-MM または yyyy（未来は不可）", "Use yyyy-MM or yyyy (no future dates)."),
        new("gui.resale.warrantyDate", "yyyy-MM で入力してください。", "Use yyyy-MM."),
        new("gui.resale.invalidChars", "使用できない文字（制御・書式文字など）を含みます。", "Contains unsupported characters (control or formatting characters, etc.)."),
        new("gui.resale.tooLong", "{limit} 文字以内にしてください。", "Use at most {limit} characters."),
        new("gui.resale.invalid", "記入欄のエラーを直すと下書きが表示されます。", "Correct the marked fields to see the draft."),
        new("gui.resale.saveFailed", "記入またはファイルを保存できませんでした。", "Could not save the notes or file."),
        new("gui.resale.measureFailed", "計測結果を作成できませんでした。", "Could not create the measurement result."),
        new("gui.resale.saved", "保存しました。", "Saved."),
        new("gui.resale.notesUnread", "保存した記入を読み取れませんでした。", "Could not read the saved notes."),
        new("gui.resale.noWrite", "開いた結果のドライブには保存できません。", "Choose a location outside the opened result's drive."),
        new("gui.resale.compare", "届いた PC を見比べる（出品者のファイルを選ぶ）…", "Compare with the seller's file…"),
        new("gui.resale.compareHint", "左で選んだ PC の計測を、出品者のファイルと見比べます。", "Compares the PC chosen on the left with the seller's file."),
        new("gui.resale.compareBack", "説明文の下書きに戻る", "Back to the listing draft"),
        new("gui.resale.showSame", "同じ値も表示（{count}）", "Show the same values ({count})"),
        new("gui.resale.hideSame", "同じ値を隠す（{count}）", "Hide the same values ({count})"),
        new("gui.resale.claims", "出品説明と見比べる（手入力）…", "Compare with the listing text…"),
        new("gui.resale.claimsHint", "出品ページの記載を写すと、左で選んだ PC の計測と並べます。", "Type what the listing says. It is shown next to the measurement of the PC chosen on the left."),
        new("gui.resale.claimCpu", "CPU（例: i5-8250U）", "CPU (for example i5-8250U)"),
        new("gui.resale.claimMemory", "メモリ（GB。例: 16）", "Memory in GB (for example 16)"),
        new("gui.resale.claimStorage", "ドライブ（例: SSD 512 GB）", "Drive (for example SSD 512 GB)"),
    ];
}

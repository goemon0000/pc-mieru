using PcMieru.Core.Hardware.Display;

namespace PcMieru.Gui;

internal static class DisplayProtectionStrings
{
    public static readonly StringEntry[] All =
    [
        new("gui.hw.protection.open", "HDCP・DRM を確認", "Check HDCP and DRM"),
        new("gui.hw.protection.title", "HDCP・DRM 診断", "HDCP and DRM diagnostics"),
        new("gui.hw.protection.again", "再実行", "Run again"),
        new("gui.hw.protection.pending", "表示経路を確認しています…", "Checking display paths…"),
        new("gui.hw.protection.changed", "表示構成またはデスクトップが変わりました。再実行してください。", "The display configuration or desktop changed. Run the check again."),
        new("gui.hw.protection.unavailable", "この起動モードでは SensorHost を利用できません。", "SensorHost is unavailable in this mode."),
        new("gui.hw.protection.unconfirmed", "未確認", "Unconfirmed"),
        new("gui.hw.protection.empty", "アクティブな表示経路はありません。", "There are no active display paths."),
        new("gui.hw.protection.omitted", "上限のため未採取 {count} 経路", "Paths not collected because of the limit ({count})"),
        new("gui.hw.protection.screen", "画面 {n}", "Screen {n}"),
        new("gui.hw.protection.output", "出力種別", "Output technology"),
        new("gui.hw.protection.connector", "物理コネクタ", "Physical connector"),
        new("gui.hw.protection.capability", "コネクタの HDCP 能力", "Connector HDCP capability"),
        new("gui.hw.protection.actual", "現在の HDCP", "Current HDCP state"),
        new("gui.hw.protection.playready", "PC 全体の PlayReady ハードウェア DRM", "PC-wide PlayReady hardware DRM"),
        new("gui.hw.protection.playreadyUnchecked", "非パッケージ版からの読み取り到達性が未確認です。", "Read-only access from this unpackaged build is unverified."),
        new("gui.hw.protection.cause", "再生画質の原因は判定できません。普段の再生状態で再実行し、接続構成を変えて比較した場合は時刻と変更した条件を記録してください。対応機器・配線・ブラウザーの条件はサービスの公式情報で確認してください。", "Playback quality cause is indeterminate. Run again during normal playback. If you compare connection setups, note the time and what changed. Check the service's official device, connection, and browser requirements."),
        new("gui.hw.protection.supported", "対応", "Supported"),
        new("gui.hw.protection.unsupported", "非対応", "Unsupported"),
        new("gui.hw.protection.indeterminate", "判定できない", "Indeterminate"),
        new("gui.hw.protection.hdcpActive", "この経路で HDCP 有効を観測", "Observed active HDCP on this path"),
        new("gui.hw.protection.connectorLacksHdcp", "現在の GPU 出力が HDCP 非対応と報告", "The current GPU output reports no HDCP support"),
        new("gui.hw.protection.hdcpInactive", "HDCP は現在オフ", "HDCP is currently off"),
        new("gui.hw.protection.ambiguousOutput", "物理出力との一意な対応を確認できません", "A unique physical output could not be verified"),
        new("gui.hw.protection.indirectOutput", "間接表示（Miracast・DisplayLink など）のため HDCP を読み取れません", "HDCP cannot be read on an indirect display (Miracast, DisplayLink and the like)"),
        new("gui.hw.protection.topologyChanged", "採取中に表示経路が変わりました", "The display path changed during the check"),
        new("gui.hw.protection.authenticationFailed", "OPM の認証を確認できません", "OPM authentication could not be verified"),
        new("gui.hw.protection.driverStatus", "ドライバーから正常な状態を取得できません", "The driver did not report a normal status"),
        new("gui.hw.protection.apiUnavailable", "API から判定に必要な値を取得できません", "The API did not supply the evidence needed for a verdict"),
        new("gui.hw.protection.accessDenied", "読み取りが拒否されました", "The read was denied"),
        new("gui.hw.protection.deadlineExceeded", "診断の期限を超えました", "The check reached its deadline"),
        new("gui.hw.protection.conflictingEvidence", "能力と現在の状態が矛盾しています", "The capability and current state conflict"),
        new("gui.hw.protection.certificateRevocationUnchecked", DisplayProtectionReport.CertificateRevocationUncheckedJa,
            DisplayProtectionReport.CertificateRevocationUncheckedEn),
        new("gui.hw.protection.tech.dp", "外部 DisplayPort", "External DisplayPort"),
        new("gui.hw.protection.tech.edp", "内蔵 DisplayPort (eDP)", "Embedded DisplayPort (eDP)"),
        new("gui.hw.protection.tech.tunnel", "DisplayPort USB トンネル", "DisplayPort USB tunnel"),
        new("gui.hw.protection.tech.wired", "間接表示（有線）", "Indirect display (wired)"),
        new("gui.hw.protection.tech.virtual", "間接表示（仮想）", "Indirect display (virtual)"),
        new("gui.hw.protection.tech.internal", "内蔵", "Internal"),
    ];
}

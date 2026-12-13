using PcMieru.Core.Hardware.Native;

namespace PcMieru.Core.Hardware.Display;

public sealed record DisplayProtectionRow(
    string DisplayId, string Label, DateTime TakenAtUtc,
    Value<string> OutputTechnology, Value<string> ConnectorType,
    Value<bool> HdcpCapability, Value<bool> HdcpActual,
    string Verdict, string[] ReasonCodes)
{
    public string? AdapterVendor { get; init; }
}

public sealed record DisplayProtectionReport(
    DateTime TakenAtUtc, long TopologyGeneration, ValueStatus DisplaysState, DisplayProtectionRow[] Displays,
    Value<bool> PlayReadyHardwareDrm, int OmittedCount, string? Detail = null)
{
    public const string UnverifiedPlayReady = "Read-only availability for the unpackaged desktop build has not been verified";
    public const string CertificateRevocationUncheckedJa = "証明書の失効状況は確認していません";
    public const string CertificateRevocationUncheckedEn = "Certificate revocation status has not been checked";
    public string SchemaVersion => "pcm-display-protection/1";
    public bool Redacted => true;
}

internal static class DisplayProtection
{
    public const int MaxPaths = 16;
    public const int OverallMs = 8000;
    public const int NativeMs = 7700;
    public const int RouteMs = 2000;
    public const string Ccd = "QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)";
    public const string Enumeration = "OPMGetVideoOutputsFromHMONITOR";
    public const string Connector = "OPM_GET_CONNECTOR_TYPE";
    public const string Capability = "OPM_GET_SUPPORTED_PROTECTION_TYPES";
    public const string Actual = "OPM_GET_ACTUAL_PROTECTION_LEVEL(HDCP)";
    public const string PlayReady = "PlayReadyStatics.CheckSupportedHardware(HardwareDRM)";

    public static DisplayProtectionReport Empty(ValueStatus status, string detail) =>
        new(DateTime.UtcNow, 0, status, [], Value.Missing<bool>(status, PlayReady, detail), 0, detail);

    public static DisplayProtectionRow Missing(DisplayProtectionRow row, ValueStatus status, string reason, string evidence) =>
        WithEvidence(row, Value.Missing<string>(status, Connector, evidence),
            Value.Missing<bool>(status, Capability, evidence), Value.Missing<bool>(status, Actual, evidence), reason);

    public static DisplayProtectionRow WithEvidence(DisplayProtectionRow row, Value<string> connector,
        Value<bool> capability, Value<bool> actual, string? blockingReason)
    {
        var verdict = "indeterminate";
        var reason = blockingReason;
        if (reason is null)
        {
            if (capability is { Status: ValueStatus.Ok, Data: false } && actual is { Status: ValueStatus.Ok, Data: true })
            {
                reason = "conflictingEvidence";
            }
            else if (actual is { Status: ValueStatus.Ok, Data: true })
            {
                verdict = "supported";
                reason = "hdcpActive";
            }
            else if (capability is { Status: ValueStatus.Ok, Data: false })
            {
                verdict = "unsupported";
                reason = "connectorLacksHdcp";
            }
            else
            {
                reason = actual is { Status: ValueStatus.Ok, Data: false } ? "hdcpInactive" : "apiUnavailable";
            }
        }

        return row with { ConnectorType = connector, HdcpCapability = capability, HdcpActual = actual,
            Verdict = verdict, ReasonCodes = [reason] };
    }

    public static DisplayProtectionReport Changed(DisplayProtectionReport report) =>
        Empty(ValueStatus.Gone, "topologyChanged") with { TakenAtUtc = report.TakenAtUtc };

    public static ValueStatus CcdError(int error) => error switch
    {
        5 => ValueStatus.Denied,     // ERROR_ACCESS_DENIED
        50 => ValueStatus.Unsupported, // ERROR_NOT_SUPPORTED
        122 => ValueStatus.Gone,   // ERROR_INSUFFICIENT_BUFFER after the bounded topology retries
        _ => ValueStatus.Error,
    };

    public static string Technology(int value) => value switch
    {
        -1 => "OTHER", 0 => "HD15", 1 => "SVIDEO", 2 => "COMPOSITE_VIDEO", 3 => "COMPONENT_VIDEO", 4 => "DVI",
        5 => "HDMI", 6 => "LVDS", 8 => "D_JPN", 9 => "SDI", 10 => "DISPLAYPORT_EXTERNAL",
        11 => "DISPLAYPORT_EMBEDDED", 12 => "UDI_EXTERNAL", 13 => "UDI_EMBEDDED", 14 => "SDTVDONGLE",
        15 => "MIRACAST", 16 => "INDIRECT_WIRED", 17 => "INDIRECT_VIRTUAL", 18 => "DISPLAYPORT_USB_TUNNEL",
        int.MinValue => "INTERNAL",
        _ => "UNKNOWN",
    };

    public static string AdapterVendor(ActiveDisplayPath target, IReadOnlyList<DxgiAdapter> adapters) =>
        adapters.FirstOrDefault(a => (a.LuidLow, a.LuidHigh) == (target.AdapterLuidLow, target.AdapterLuidHigh))?.VendorId switch
        {
            0x10DE => "nvidia",
            0x1002 => "amd",
            0x8086 => "intel",
            null => "unknown",
            _ => "other",
        };

    // Miracast, indirect wired and indirect virtual outputs (DisplayLink and the like) never reach the GPU's OPM connector,
    // so HDCP cannot be read for them. Report that apart from a clone or an otherwise unmappable path.
    public static bool IsIndirect(ActiveDisplayPath target) => target.OutputTechnology is 15 or 16 or 17;

    // The reason code for a path that CanMap rejected: indirectOutput for 15/16/17, ambiguousOutput for everything else.
    public static string UnmappableReason(ProtectionPath path) => IsIndirect(path.Display) ? "indirectOutput" : "ambiguousOutput";

    public static bool CanMap(ProtectionPath path, IReadOnlyList<ProtectionPath> topology)
    {
        var target = path.Display;
        if (!path.TargetAvailable || target.DevicePath is null || path.GdiName is null ||
            target.AdapterLuidLow != path.SourceLuidLow || target.AdapterLuidHigh != path.SourceLuidHigh ||
            IsIndirect(target))
        {
            return false;
        }

        // Target ids and source ids are adapter-local. Also reject duplicate names/paths before consulting HMONITOR.
        return topology.Count(other =>
            (other.SourceLuidLow, other.SourceLuidHigh, other.Display.SourceId) ==
                (path.SourceLuidLow, path.SourceLuidHigh, target.SourceId) ||
            (other.Display.AdapterLuidLow, other.Display.AdapterLuidHigh, other.Display.TargetId) ==
                (target.AdapterLuidLow, target.AdapterLuidHigh, target.TargetId) ||
            string.Equals(other.GdiName, path.GdiName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(other.Display.DevicePath, target.DevicePath, StringComparison.OrdinalIgnoreCase)) == 1;
    }

    // The KMT source from the HMONITOR's GDI name must be the same source as the CCD path.
    public static bool MatchesSource(ProtectionPath path, uint luidLow, int luidHigh, uint sourceId) =>
        (path.SourceLuidLow, path.SourceLuidHigh, path.Display.SourceId) == (luidLow, luidHigh, sourceId);
}

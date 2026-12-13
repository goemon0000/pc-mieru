using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;

namespace PcMieru.Cli.Mcp;

internal sealed partial class DisplayProtectionTool(IReadOnlyDisplayProtection? reader)
{
    public const string Name = "get_display_protection";
    public const int MaxContentBytes = 48 * 1024;
    public const string SizeError = "display protection response is too large; select one displayId";
    public const string TimeoutError = "display protection observation timed out; call again";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    private const int MaxDisplays = 16;
    private readonly Guid _session = Guid.NewGuid();

    private static readonly string[] Technologies =
    [
        "OTHER", "HD15", "SVIDEO", "COMPOSITE_VIDEO", "COMPONENT_VIDEO", "DVI", "HDMI", "LVDS", "D_JPN",
        "SDI", "DISPLAYPORT_EXTERNAL", "DISPLAYPORT_EMBEDDED", "UDI_EXTERNAL", "UDI_EMBEDDED", "SDTVDONGLE",
        "MIRACAST", "INDIRECT_WIRED", "INDIRECT_VIRTUAL", "DISPLAYPORT_USB_TUNNEL", "INTERNAL",
        // Core's Technology() answers UNKNOWN for a value it does not map, and the GUI shows it as it is. Keep it ok here
        // too, so MCP does not read the same Core value as "API unavailable".
        "UNKNOWN",
    ];

    private static readonly string[] ReasonCodes =
    [
        "hdcpActive", "connectorLacksHdcp", "hdcpInactive", "ambiguousOutput", "topologyChanged",
        "authenticationFailed", "driverStatus", "apiUnavailable", "accessDenied", "deadlineExceeded",
        "conflictingEvidence", "indirectOutput",
    ];

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {
          "type":"object",
          "properties":{"displayId":{"type":"string","minLength":1,"maxLength":64,"pattern":"^[!-~]+$","description":"Display route ID from this connection. Omit for all routes."}},
          "additionalProperties":false
        }
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj)
        {
            if (obj.Any(pair => pair.Key != "displayId"))
            {
                throw new ToolException("unknown argument; only displayId is supported");
            }
            if (obj.TryGetPropertyValue("displayId", out var id) && id is null)
            {
                throw new ToolException("argument 'displayId' must be a string");
            }
        }

        var displayId = new ToolArgs(arguments, "displayId").Text("displayId", 64);
        if (displayId is not null && (displayId.Length == 0 || displayId.Any(c => c is < '!' or > '~')))
        {
            throw new ToolException("argument 'displayId' must be a non-empty ASCII ID from the current list");
        }
        return ct => RunAsync(displayId, ct);
    }

    private async Task<JsonNode?> RunAsync(string? displayId, CancellationToken ct)
    {
        if (reader is null)
        {
            throw new ToolException("display protection is unavailable in this session");
        }

        var report = await reader.ReadAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (report.DisplaysState == ValueStatus.Gone ||
            report.Displays.Any(row => row.ReasonCodes.Contains("topologyChanged", StringComparer.Ordinal)))
        {
            throw new ToolException("gone: topologyChanged; request the current list without displayId");
        }
        if (report.DisplaysState == ValueStatus.Timeout && report.Displays.Length == 0)
        {
            throw new ToolException(TimeoutError);
        }

        var displays = new List<DisplayProtectionResultRow>();
        for (var i = 0; i < Math.Min(report.Displays.Length, MaxDisplays); i++)
        {
            var row = report.Displays[i];
            // Fold the Core ID and generation into a new ID for this connection. A return to a
            // previous topology cannot revive an ID and neither the pipe identifier nor its ordinal is exposed.
            var identity = FormattableString.Invariant($"{_session:N}:{report.TopologyGeneration}:{row.DisplayId}");
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            if (displayId is null || string.Equals(displayId, id, StringComparison.Ordinal))
            {
                displays.Add(Project(row, id, i + 1));
            }
        }

        if (displayId is not null && displays.Count == 0)
        {
            // A baseline from a stalled read can carry IDs from before the connector mapping was confirmed.
            if (report.Detail == "deadlineExceeded")
            {
                throw new ToolException(TimeoutError);
            }
            if (report.DisplaysState != ValueStatus.Ok)
            {
                throw new ToolException("displayId could not be resolved; call again without displayId");
            }
            throw new ToolException("gone: displayId is unavailable; request the current list without displayId");
        }

        var omittedCount = report.OmittedCount + Math.Max(0, report.Displays.Length - MaxDisplays);
        var result = new DisplayProtectionResult(report.TakenAtUtc, report.TopologyGeneration, report.DisplaysState,
            displays.ToArray(), SafeValue(report.PlayReadyHardwareDrm, "PlayReadyStatics.CheckSupportedHardware(HardwareDRM)",
                report.PlayReadyHardwareDrm.Detail == DisplayProtectionReport.UnverifiedPlayReady ? "unverifiedDesktopSupport" : null),
            omittedCount);
        return JsonSerializer.SerializeToNode(result, DisplayProtectionToolJson.Default.DisplayProtectionResult);
    }

    private static DisplayProtectionResultRow Project(DisplayProtectionRow row, string id, int ordinal)
    {
        var reasons = row.ReasonCodes.Intersect(ReasonCodes, StringComparer.Ordinal).ToArray();
        var verdict = row.Verdict is "supported" or "unsupported" ? row.Verdict : "indeterminate";
        if (reasons.Length == 0)
        {
            reasons = ["apiUnavailable"];
            verdict = "indeterminate";
        }

        var output = SafeTechnology(row.OutputTechnology, "QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)");
        var connector = SafeTechnology(row.ConnectorType, "OPM_GET_CONNECTOR_TYPE", connector: true);
        if (output.IsOk && connector.IsOk && output.Data != connector.Data)
        {
            connector = connector with { Detail = "connectorDiffersFromOutputTechnology" };
        }

        var adapterVendor = row.AdapterVendor is "nvidia" or "amd" or "intel" or "other" ? row.AdapterVendor : "unknown";
        return new(id, FormattableString.Invariant($"Screen {ordinal}"), output, connector,
            SafeValue(row.HdcpCapability, "OPM_GET_SUPPORTED_PROTECTION_TYPES"),
            SafeValue(row.HdcpActual, "OPM_GET_ACTUAL_PROTECTION_LEVEL(HDCP)"), verdict, reasons, adapterVendor);
    }

    private static Value<string> SafeTechnology(Value<string> value, string source, bool connector = false)
    {
        if (value.IsOk && (value.Data is not { } name ||
            !(Technologies.Contains(name, StringComparer.Ordinal) || (connector && name == "RESERVED"))))
        {
            return Value.Unsupported<string>(source, "apiUnavailable");
        }
        return SafeValue(value, source);
    }

    // Allow only complete diagnostic messages assembled from fixed labels and bounded numbers.
    // Free-form details from the reader are discarded before applying the common redactor.
    private static Value<T> SafeValue<T>(Value<T> value, string source, string? detail = null) =>
        new(value.IsOk ? value.Data : default, value.Status, source, detail ?? SafeDiagnostic(value.Detail, value.Status) ?? (value.Status switch
        {
            ValueStatus.Denied => "accessDenied",
            ValueStatus.Timeout => "deadlineExceeded",
            ValueStatus.Gone => "topologyChanged",
            ValueStatus.Unsupported => "apiUnavailable",
            // SPEC-1208 3.1: notCollected is out of range / omitted, not an unavailable API, so it carries the status only.
            ValueStatus.NotCollected => null,
            ValueStatus.Error => "driverStatus",
            _ => null,
        }));

    private static string? SafeDiagnostic(string? detail, ValueStatus status) =>
        status != ValueStatus.NotCollected && detail is { Length: <= 256 } && DiagnosticPattern().IsMatch(detail)
            ? detail
            : null;

    [GeneratedRegex(@"\A(?:" +
        @"(?:CoInitializeEx|OPMGetVideoOutputsFromHMONITOR|IOPMVideoOutput::(?:StartInitialization|FinishInitialization)|RoInitialize|WindowsCreateString|RoGetActivationFactory|CheckSupportedHardware): HRESULT 0x[0-9A-F]{8}" +
        @"|OPMGetVideoOutputsFromHMONITOR: (?:returned [0-9]{1,10} outputs; one non-null output is required|EntryPointNotFoundException|DllNotFoundException)" +
        @"|StartInitialization: certificate verification failed \([0-9]{1,10} bytes\); (?:invalid driver certificate buffer|driver certificate container could not be decoded|driver certificate has no unique 2048-bit RSA key" +
        @"|driver chain does not contain a unique certificate matching the pinned Microsoft OPM root key|pinned Microsoft OPM root self-signature is invalid|driver chain does not contain the verified path to the pinned Microsoft OPM root" +
        @"|driver certificate chain has a certificate outside its validity period \(0x800B0101\)" +
        @"|(?:CertOpenStore|OPM root store|CertCreateCertificateChainEngine|CertAddCertificateContextToStore|CertGetCertificateChain|CertVerifyCertificateChainPolicy|(?:BasicConstraints|Base|MicrosoftRoot) chain policy) 0x[0-9A-F]{8})" +
        @"|(?:OPM_GET_(?:CONNECTOR_TYPE|SUPPORTED_PROTECTION_TYPES|ACTUAL_PROTECTION_LEVEL\(HDCP\)): )?(?:GetInformation HRESULT 0x[0-9A-F]{8}|unexpected OPM_STANDARD_INFORMATION length|OMAC mismatch|response nonce mismatch)" +
        @"|FinishInitialization: unexpected RSA ciphertext size|IOPMVideoOutput: cryptographic verification could not be completed" +
        @"|OPM status 0x[0-9A-F]{8}(?: (?:OPM_STATUS_LINK_LOST|OPM_STATUS_RENEGOTIATION_REQUIRED|OPM_STATUS_TAMPERING_DETECTED|OPM_STATUS_REVOKED_HDCP_DEVICE_ATTACHED)(?:, )?){0,4}" +
        @"|Protection flags 0x[0-9A-F]{8}|Unrecognized protection level [0-9]{1,10}" +
        @"|PlayReady WinRT entry point unavailable|CheckSupportedHardware returned an invalid boolean)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex DiagnosticPattern();

    public static JsonNode? Redact(JsonObject data, IRedactor redactor)
    {
        var redacted = redactor.RedactJson(data.DeepClone());
        if (redacted is not JsonObject copy)
        {
            return redacted;
        }

        // Fixed wire tokens can happen to match a host or user name. Only the projected constants
        // and generated IDs are restored here, never a string from the driver or from the request.
        copy["schemaVersion"] = data["schemaVersion"]!.DeepClone();
        copy["displaysState"] = data["displaysState"]!.DeepClone();
        copy["takenAtUtc"] = data["takenAtUtc"]!.DeepClone();
        copy["opmCertificateRevocation"] = data["opmCertificateRevocation"]!.DeepClone();
        RestoreReading(data["playReadyHardwareDrm"]!, copy["playReadyHardwareDrm"]!);
        var original = data["displays"]!.AsArray();
        var target = copy["displays"]!.AsArray();
        for (var i = 0; i < original.Count; i++)
        {
            foreach (var key in new[] { "displayId", "label", "verdict", "reasonCodes", "adapterVendor" })
            {
                target[i]![key] = original[i]![key]!.DeepClone();
            }
            foreach (var key in new[] { "outputTechnology", "connectorType", "hdcpCapability", "hdcpActual" })
            {
                RestoreReading(original[i]![key]!, target[i]![key]!);
            }
        }
        return copy;

        static void RestoreReading(JsonNode original, JsonNode copy)
        {
            foreach (var key in new[] { "value", "status", "source" })
            {
                if (original[key] is { } token)
                {
                    copy[key] = token.DeepClone();
                }
            }
        }
    }
}

internal sealed record DisplayProtectionResult(
    DateTime TakenAtUtc, long TopologyGeneration, ValueStatus DisplaysState, DisplayProtectionResultRow[] Displays,
    Value<bool> PlayReadyHardwareDrm, int OmittedCount)
{
    public string SchemaVersion => "pcm-display-protection/1";
    public bool Redacted => true;
    public DisplayProtectionNotice OpmCertificateRevocation => new(
        DisplayProtectionReport.CertificateRevocationUncheckedJa, DisplayProtectionReport.CertificateRevocationUncheckedEn);
}

internal sealed record DisplayProtectionNotice(string Ja, string En);

internal sealed record DisplayProtectionResultRow(
    string DisplayId, string Label, Value<string> OutputTechnology, Value<string> ConnectorType,
    Value<bool> HdcpCapability, Value<bool> HdcpActual, string Verdict, string[] ReasonCodes, string AdapterVendor);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DisplayProtectionResult))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
internal partial class DisplayProtectionToolJson : JsonSerializerContext;

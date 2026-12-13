using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

internal enum TimelineCategory { All, Application, System, Display }
internal enum EventGroup { Application, System, Update, Device, Service, Whea }

internal sealed record EventDefinition(string Channel, string Provider, int Id, string Kind, string Source,
    TimelineCategory Category, byte[] Versions, string[] Paths)
{
    public bool Supports(byte version) => Versions.Contains(version);
}

// Reserved[i] > 0 fixes group i at that many reads. Zero (or no array) means the group shares the rest evenly.
internal sealed record EventSelection(string Channel, EventDefinition[][] Groups, int[]? Reserved = null);

internal static partial class DiagnosticEventFields
{
    internal const string Application = "Application";
    internal const string System = "System";
    internal const string UpdateChannel = "Microsoft-Windows-WindowsUpdateClient/Operational";
    internal const string DeviceChannel = "Microsoft-Windows-Kernel-PnP/Configuration";

    private static readonly EventDefinition[] App =
    [
        Def(Application, "Application Error", 1000, "applicationFault", "applicationError", TimelineCategory.Application,
            [0], "AppName", "ModuleName", "ExceptionCode"),
        Def(Application, "Application Hang", 1002, "applicationHang", "applicationHang", TimelineCategory.Application,
            [0], "AppName", "HangType"),
        Def(Application, ".NET Runtime", 1026, "dotNetTermination", "dotNetRuntime", TimelineCategory.Application, [0]),
        Def(Application, "Windows Error Reporting", 1001, "werReport", "windowsErrorReporting", TimelineCategory.All,
            [0], "EventName"),
    ];
    private static readonly string[] ApplicationWerNames =
        ["APPCRASH", "BEX", "BEX64", "CLR20r3", "AppHangB1", "AppHangXProcB1"];
    private static readonly string[] DisplayWerNames = ["LiveKernelEvent"];
    private static readonly string[] AllWerNames = [.. ApplicationWerNames, .. DisplayWerNames];

    public static IReadOnlyList<string> WerNames(TimelineCategory category) => category switch
    {
        TimelineCategory.Application => ApplicationWerNames,
        TimelineCategory.Display => DisplayWerNames,
        _ => AllWerNames,
    };

    private static readonly EventDefinition[] SystemAnchors =
    [
        Def(System, "Microsoft-Windows-WER-SystemErrorReporting", 1001, "bugCheck", "systemErrorReporting",
            TimelineCategory.System, [0, 1], "param1"),
        Def(System, "Microsoft-Windows-Kernel-Power", 41, "unexpectedRestart", "kernelPower",
            TimelineCategory.System, [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10], "BugcheckCode", "SleepInProgress", "PowerButtonTimestamp",
            "LongPowerButtonPressDetected"),
        Def(System, "Display", 4101, "displayRecovery", "display", TimelineCategory.Display, [0]),
        .. new[] { 13, 14, 153 }.Select(id => Def(System, "nvlddmkm", id, "gpuDriverEvent", "nvidiaDriver", TimelineCategory.Display, [0])),
    ];

    private static readonly EventDefinition[] Services = new[]
    {
        (7000, "serviceStartFailed"), (7001, "serviceDependencyFailed"), (7009, "serviceConnectionTimeout"),
        (7011, "serviceTransactionTimeout"), (7023, "serviceTerminatedWithError"), (7024, "serviceSpecificError"),
        (7026, "driverLoadFailed"), (7031, "serviceUnexpectedTermination"), (7034, "serviceUnexpectedTermination"),
        (7045, "serviceRegistered"),
    }.Select(item => Def(System, "Service Control Manager", item.Item1, item.Item2, "serviceControlManager",
        TimelineCategory.All, [0], item.Item1 switch
        {
            7000 or 7023 or 7024 => ["param1", "param2"],
            7001 => ["param1", "param3"],
            7009 or 7011 => ["param2"],
            7045 => ["ServiceName", "ServiceType", "StartType"],
            _ => ["param1"],
        })).ToArray();

    private static readonly EventDefinition[] Devices =
    [
        Def(DeviceChannel, "Microsoft-Windows-Kernel-PnP", 400, "deviceConfigured", "kernelPnp", TimelineCategory.All,
            [0, 1], "DriverVersion", "DriverDate", "DriverName", "Status"),
        Def(DeviceChannel, "Microsoft-Windows-Kernel-PnP", 410, "deviceStarted", "kernelPnp", TimelineCategory.All,
            [0, 1], "DriverName"),
        Def(DeviceChannel, "Microsoft-Windows-Kernel-PnP", 411, "deviceStartProblem", "kernelPnp", TimelineCategory.All,
            [0, 1], "DriverName", "Status", "Problem"),
    ];

    public static EventSelection[] Anchors(TimelineCategory category)
    {
        EventSelection Select(string channel, EventDefinition[] definitions) => new(channel, definitions
            .Where(row => category == TimelineCategory.All || row.Category == TimelineCategory.All || row.Category == category)
            .GroupBy(row => row.Category).Select(group => group.ToArray()).ToArray());
        return category switch
        {
            TimelineCategory.Application => [Select(Application, App)],
            TimelineCategory.System => [Select(System, SystemAnchors)],
            _ => [Select(Application, App), Select(System, SystemAnchors)],
        };
    }

    public static IReadOnlyList<EventSelection> Context { get; } =
    [
        new(System, [Updates(System), Services]),
        new(UpdateChannel, [Updates(UpdateChannel)]),
        new(DeviceChannel, [Devices]),
    ];

    // WHEA-Logger rows explain a Kernel-Power 41 anchor. They get one small group of their own so a burst of
    // corrected errors cannot take reads from the update and service groups.
    public const int WheaReads = 16;
    internal const string WheaProvider = "Microsoft-Windows-WHEA-Logger";
    internal const string WheaSource = "wheaLogger";

    // Event id -> (error class, severity) from the provider manifest: level 2 is uncorrected, level 3 is corrected.
    private static readonly (int Id, string Class, string Severity, byte[] Versions)[] WheaIds =
    [
        (1, "unspecified", "uncorrected", [0]),
        (16, "pcieDevice", "uncorrected", [0, 1]), (17, "pcieDevice", "corrected", [0, 1]),
        (18, "processor", "uncorrected", [0]), (19, "processor", "corrected", [0]),
        (20, "processor", "uncorrected", [0]), (21, "processor", "corrected", [0]),
        (22, "memory", "uncorrected", [0]), (23, "memory", "corrected", [0]),
        (24, "pciBus", "uncorrected", [0]), (25, "pciBus", "corrected", [0]),
        (26, "pciDevice", "uncorrected", [0]), (27, "pciDevice", "corrected", [0]),
        (28, "arm", "corrected", [0]), (29, "arm", "corrected", [0]),
        (40, "pcieDevice", "uncorrected", [0, 1]), (41, "pcieDevice", "corrected", [0, 1]),
        (42, "pciBus", "uncorrected", [0]), (43, "pciBus", "corrected", [0]),
        (44, "pciDevice", "uncorrected", [0]), (45, "pciDevice", "corrected", [0]),
        (46, "memory", "uncorrected", [0]), (47, "memory", "corrected", [0]),
        (48, "processor", "uncorrected", [0]), (49, "processor", "corrected", [0]),
    ];

    private static readonly EventDefinition[] Whea = WheaIds.Select(item => Def(System, WheaProvider, item.Id,
        "wheaHardwareError", WheaSource, TimelineCategory.All, item.Versions, "ErrorSource")).ToArray();

    // The System context with the WHEA group appended last. Used only when a Kernel-Power 41 anchor was found.
    public static IReadOnlyList<EventSelection> PowerContext { get; } =
    [
        new(System, [Updates(System), Services, Whea], [0, 0, WheaReads]),
        Context[1],
        Context[2],
    ];

    public static IReadOnlyList<EventSelection> ContextFor(IEnumerable<ObservedEvent> anchors) =>
        anchors.Any(IsPowerLoss) ? PowerContext : Context;

    public static bool IsPowerLoss(ObservedEvent row) => row.Kind == "unexpectedRestart";

    public static EventSelection[] Failures(string category) => category switch
    {
        "service" => [new(System, [Services.Where(row => row.Id is not (7026 or 7045)).ToArray()])],
        "driver" => [new(System, [Services.Where(row => row.Id == 7026).ToArray()])],
        _ => Context.Take(2).Select(source => new EventSelection(source.Channel,
            [source.Groups[0].Where(row => row.Id != 19).ToArray()])).ToArray(),
    };

    private static EventDefinition[] Updates(string channel) => new[]
    {
        (19, "updateInstalled"), (20, "updateInstallFailed"), (25, "updateSearchFailed"), (31, "updateDownloadFailed"),
    }.Select(item => Def(channel, "Microsoft-Windows-WindowsUpdateClient", item.Item1, item.Item2, "windowsUpdateClient",
        TimelineCategory.All, [0, 1], item.Item1 == 19 ? ["updateTitle"] : ["errorCode", "updateTitle"])).ToArray();

    private static EventDefinition Def(string channel, string provider, int id, string kind, string source,
        TimelineCategory category, byte[] versions, params string[] names) =>
        new(channel, provider, id, kind, source, category, versions,
            names.Select(name => $"Event/EventData/Data[@Name='{name}']").ToArray());

    public static EventGroup Group(EventDefinition definition) => definition.Source switch
    {
        "windowsUpdateClient" => EventGroup.Update,
        "kernelPnp" => EventGroup.Device,
        "serviceControlManager" => EventGroup.Service,
        WheaSource => EventGroup.Whea,
        _ => definition.Channel == Application ? EventGroup.Application : EventGroup.System,
    };

    public static (string Kind, Dictionary<string, Value<string>> Fields)? Project(EventDefinition definition,
        byte version, EventCell[] data, string? renderIssue, TimelineCategory category, EventAliases aliases)
    {
        var fields = new Dictionary<string, Value<string>>(StringComparer.Ordinal);
        var kind = definition.Kind;
        var source = definition.Source;
        if (!definition.Supports(version))
        {
            fields["details"] = Value.Unsupported<string>(source, "schemaVersion");
            return (kind, fields);
        }
        if (renderIssue is not null)
        {
            fields["details"] = Value.Missing<string>(DiagnosticEventReader.Status(renderIssue), source, renderIssue);
            return (kind, fields);
        }

        void Add(string name, int index, Func<EventCell, string?> parse)
        {
            var cell = data[index];
            var value = parse(cell);
            fields[name] = value is not null ? Value.Ok(value, source)
                : cell.Missing || cell.Text == ""
                    ? Value.NotCollected<string>(source, "fieldMissing")
                    : Value.Failed<string>(source, "invalidField");
        }

        string? Alias(EventCell cell, string type) => string.IsNullOrWhiteSpace(cell.Text) ? null
            : aliases.Name(definition.Channel, definition.Provider, type, cell.Text);

        switch (kind)
        {
            case "applicationFault":
                Add("application", 0, cell => Alias(cell, "app"));
                Add("module", 1, cell => Alias(cell, "module"));
                Add("exceptionCode", 2, cell => Hex(cell, bare: true));
                break;
            case "applicationHang":
                Add("application", 0, cell => Alias(cell, "app"));
                Add("hangType", 1, cell => cell.Text switch
                {
                    "Cross-thread" => "crossThread", "Cross-process" => "crossProcess",
                    "Cross-thread;Cross-process" => "crossThreadCrossProcess",
                    "Cross-thread;Activation" => "crossThreadActivation", "Top level window is idle" => "idleWindow",
                    "Quiesce" => "quiesce", "AppHangB1" => "appHangB1", "Unknown" => "unknown", _ => null,
                });
                break;
            case "werReport":
                var name = data[0].Text;
                if (name is null || !WerNames(category).Contains(name, StringComparer.Ordinal))
                {
                    return null;
                }
                kind = name == "LiveKernelEvent" ? "liveKernelReport" : "applicationWer";
                fields["eventName"] = Value.Ok(name, source);
                break;
            case "bugCheck":
                Add("stopCode", 0, cell => cell.Text is { Length: >= 10 } text
                    && (text.Length == 10 || text[10] is ' ' or '(') ? Hex(new(text[..10], null)) : null);
                break;
            case "unexpectedRestart":
                Add("bugcheckCode", 0, cell => Hex(cell, decimalText: true));
                // Only the yes/no answers leave this event. The button time itself and the sleep state code stay out.
                Add("sleepInProgress", 1, cell => Flag(cell, cell.Number != 0));
                Add("powerButtonTimestampSet", 2, cell => Flag(cell, cell.Number != 0));
                Add("longPowerButtonPressDetected", 3, cell => Flag(cell, cell.Number != 0));
                break;
            case "wheaHardwareError":
                var whea = WheaIds.First(item => item.Id == definition.Id);
                fields["errorClass"] = Value.Ok(whea.Class, source);
                fields["severity"] = Value.Ok(whea.Severity, source);
                Add("errorSource", 0, cell => cell.Number is <= uint.MaxValue
                    ? cell.Number.Value.ToString(CultureInfo.InvariantCulture) : null);
                break;
            case "deviceConfigured":
                Add("driverVersion", 0, cell => cell.Text is { Length: <= 23 } versionText && DriverVersion().IsMatch(versionText) &&
                    versionText.Split('.').All(part => ushort.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                        ? versionText : null);
                Add("driverDate", 1, cell => DateOnly.TryParseExact(cell.Text, ["MM/dd/yyyy", "yyyy-MM-dd"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null);
                Add("infName", 2, cell => InfName().IsMatch(cell.Text ?? "") ? cell.Text!.ToLowerInvariant() : null);
                Add("status", 3, cell => Hex(cell));
                break;
            case "deviceStarted":
            case "deviceStartProblem":
                Add("infName", 0, cell => InfName().IsMatch(cell.Text ?? "") ? cell.Text!.ToLowerInvariant() : null);
                if (data.Length == 3)
                {
                    Add("status", 1, cell => Hex(cell));
                    Add("problem", 2, cell => Hex(cell));
                }
                break;
            case "updateInstalled":
            case "updateInstallFailed":
            case "updateSearchFailed":
            case "updateDownloadFailed":
                var hasError = data.Length == 2;
                if (hasError)
                {
                    Add("errorCode", 0, cell => Hex(cell));
                }
                var kb = KbNumber().Match(data[hasError ? 1 : 0].Text ?? "");
                fields["kb"] = kb.Success ? Value.Ok(kb.Value.ToUpperInvariant(), source)
                    : Value.NotCollected<string>(source, "fieldMissing");
                break;
            case "serviceRegistered":
                Add("service", 0, cell => Alias(cell, "service"));
                Add("serviceType", 1, cell => cell.Text switch
                {
                    "user mode service" => "userMode", "kernel mode driver" => "kernelDriver",
                    "file system driver" => "fileSystemDriver", "recognizer driver" => "recognizerDriver", _ => null,
                });
                Add("startType", 2, cell => cell.Text switch
                {
                    "boot start" => "boot", "system start" => "system", "auto start" => "automatic",
                    "demand start" => "manual", "disabled" => "disabled", _ => null,
                });
                break;
            default:
                if (Group(definition) == EventGroup.Service)
                {
                    // 7026 can contain several driver names in one insertion. Keep it opaque.
                    Add(definition.Id == 7026 ? "driver" : "service", 0,
                        cell => Alias(cell, definition.Id == 7026 ? "driver" : "service"));
                    if (data.Length == 2)
                    {
                        Add("errorCode", 1, cell => Hex(cell, decimalText: true));
                    }
                }
                break;
        }
        return (kind, fields);
    }

    private static string? Flag(EventCell cell, bool value) =>
        cell.Number is null ? null : value ? "true" : "false";

    private static string? Hex(EventCell cell, bool bare = false, bool decimalText = false)
    {
        if (cell.Number is <= uint.MaxValue)
        {
            return FormattableString.Invariant($"0x{cell.Number.Value:X8}");
        }
        if (cell.Text is not { Length: > 0 and <= 10 } text)
        {
            return null;
        }
        var prefixed = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = prefixed ? text.AsSpan(2) : text.AsSpan();
        if ((prefixed && digits.Length <= 8 || bare && digits.Length == 8) &&
            uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
        {
            return FormattableString.Invariant($"0x{hex:X8}");
        }
        return decimalText && uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? FormattableString.Invariant($"0x{number:X8}") : null;
    }

    [GeneratedRegex(@"\A[0-9]{1,5}(?:\.[0-9]{1,5}){3}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex DriverVersion();
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]{0,63}\.inf\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    internal static partial Regex InfName();
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])KB[0-9]{6,8}(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex KbNumber();
}

internal sealed class EventAliases
{
    private static readonly Dictionary<string, string> PublicApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["explorer.exe"] = "explorer.exe", ["dwm.exe"] = "dwm.exe",
    };
    private static readonly Dictionary<string, string> PublicModules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ntdll.dll"] = "ntdll.dll", ["KernelBase.dll"] = "KernelBase.dll", ["kernel32.dll"] = "kernel32.dll",
        ["ucrtbase.dll"] = "ucrtbase.dll", ["coreclr.dll"] = "coreclr.dll", ["nvwgf2umx.dll"] = "nvwgf2umx.dll",
    };
    private static readonly Dictionary<string, string> PublicServices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wuauserv"] = "wuauserv", ["WinDefend"] = "WinDefend",
    };

    private readonly Dictionary<(string Channel, string Provider, string Type, string Digest), string> _names = [];
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    public string Name(string channel, string provider, string type, string raw)
    {
        var publicNames = type switch
        {
            "app" => PublicApps,
            "module" => PublicModules,
            "service" => PublicServices,
            _ => null,
        };
        if (publicNames is not null && publicNames.TryGetValue(raw, out var known))
        {
            return known;
        }
        // The response-local index has fixed-size keys even for names near the rendering limit.
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(MemoryMarshal.AsBytes(raw.AsSpan()), digest);
        var key = (channel, provider, type, Convert.ToHexString(digest));
        if (!_names.TryGetValue(key, out var name))
        {
            var ordinal = _counts.GetValueOrDefault(type) + 1;
            _counts[type] = ordinal;
            name = FormattableString.Invariant($"{type}-{ordinal}");
            _names.Add(key, name);
        }
        return name;
    }
}

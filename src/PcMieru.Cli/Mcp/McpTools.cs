using System.Text.Json.Nodes;
using PcMieru.Checks;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;
using PcMieru.Party.View;

namespace PcMieru.Cli.Mcp;

/// <summary>A bad argument or a "no such thing" answer. Returned to the model as a tool error it can act on.</summary>
internal sealed class ToolException(string message) : Exception(message);

internal sealed record McpTool(
    string Name,
    string Title,
    string Description,
    JsonObject InputSchema,
    bool Observes,
    Func<JsonNode?, Func<CancellationToken, Task<JsonNode?>>> Prepare)
{
    public McpTool(string name, string title, string description, JsonObject inputSchema, bool observes,
        Func<JsonNode?, CancellationToken, Task<JsonNode?>> run)
        : this(name, title, description, inputSchema, observes, args => ct => run(args, ct))
    {
    }
}

/// <summary>
/// The read-only tools. This file and the rest of Mcp/ see <see cref="IReadOnlyInsights"/>, <see cref="IReadOnlyCheckHistory"/>,
/// <see cref="IReadOnlyHardwareDetails"/>, <see cref="IReadOnlyHardwareHistory"/> and <see cref="IReadOnlyPartyView"/>: no process control, no
/// services, no Helper, nothing that saves or moves a check result or the game's save (a test greps the sources and pins the constructor).
/// Descriptions are fixed text; names found on the PC only ever travel inside the JSON results.
/// </summary>
internal sealed class McpTools
{
    public const int MaxFilterLength = 128;
    public const int MaxTop = 200;
    public const int MaxDurationSec = 30;

    /// <summary>The limits of <c>get_hardware_history</c> (SPEC-1208 §5.2): the window and observation in seconds, the points per answer.</summary>
    public const int MaxHistoryWindowSec = 120;
    public const int MaxHistoryLimit = 60;
    public const int DefaultHistoryLimit = 30;
    public const int MaxHistoryObserveSec = 30;

    private static readonly string HistoryMetricEnum = string.Join(",", HardwareHistoryMetrics.All.Select(static m => "\"" + m + "\""));

    /// <param name="insights">What may be asked about the PC.</param>
    /// <param name="history">The saved checks, for reading only (from <c>CheckHistory.OpenReadOnly</c>).</param>
    /// <param name="historyRedactor">
    /// Applied to what <c>get_check_history</c> and <c>get_hardware_history</c> return, on top of the server's own redactor. A check result
    /// and a history of live values are meant to be shared, so they stay redacted even when the server was started with redaction off.
    /// </param>
    /// <param name="partyView">The Parts Life save, for reading only (<see cref="PartyViewReader"/>). The tool never opens the game or its window.</param>
    /// <param name="hardwareDetails">The connection's read-only parts reader.</param>
    /// <param name="displayProtection">The on-demand display protection reader.</param>
    /// <param name="hardwareHistory">The live values this session has already observed, for reading and bounded observing only (SPEC-1208 §5.2); null is a history with nothing in it.</param>
    public McpTools(IReadOnlyInsights insights, IReadOnlyCheckHistory history, IRedactor historyRedactor, IReadOnlyPartyView partyView,
        IReadOnlyHardwareDetails? hardwareDetails = null, IReadOnlyDisplayProtection? displayProtection = null,
        IReadOnlyHardwareHistory? hardwareHistory = null, IReadOnlyWindowsCrashTimeline? crashTimeline = null,
        IReadOnlyWindowsReliability? reliability = null, IReadOnlyWindowsFailures? failures = null,
        IReadOnlyWindowsBootDurations? bootDurations = null, IReadOnlyWindowsStartup? startup = null,
        IReadOnlyWindowsDefender? defender = null)
        : this(insights, history, historyRedactor, partyView, CheckFeatures.GpuLoadOpen, hardwareDetails, displayProtection, hardwareHistory,
            crashTimeline, reliability, failures, bootDurations, startup, defender)
    {
    }

    /// <param name="gpuOffered">
    /// Whether <c>get_check_history</c> names gpu among the kinds it takes (DESIGN-D §2). The product passes the gate (<see cref="CheckFeatures.GpuLoadOpen"/>,
    /// true since 0.7.0); only a test assembly can pass anything else. There is no switch for it in the environment, the registry or an argument.
    /// </param>
    internal McpTools(IReadOnlyInsights insights, IReadOnlyCheckHistory history, IRedactor historyRedactor, IReadOnlyPartyView partyView,
        bool gpuOffered, IReadOnlyHardwareDetails? hardwareDetails = null, IReadOnlyDisplayProtection? displayProtection = null,
        IReadOnlyHardwareHistory? hardwareHistory = null, IReadOnlyWindowsCrashTimeline? crashTimeline = null,
        IReadOnlyWindowsReliability? reliability = null, IReadOnlyWindowsFailures? failures = null,
        IReadOnlyWindowsBootDurations? bootDurations = null, IReadOnlyWindowsStartup? startup = null,
        IReadOnlyWindowsDefender? defender = null, bool redactionEnabled = true, TimeSpan? serialReadLimit = null)
    {
        var displayTool = new DisplayProtectionTool(displayProtection);
        var timelineTool = new WindowsCrashTimelineTool(crashTimeline, historyRedactor);
        var reliabilityTool = new WindowsReliabilityTool(reliability, historyRedactor);
        var failuresTool = new WindowsFailuresTool(failures, historyRedactor);
        var bootDurationsTool = new WindowsBootDurationsTool(bootDurations, historyRedactor);
        var startupTool = new WindowsStartupTool(startup, historyRedactor);
        var defenderTool = new WindowsDefenderTool(defender, historyRedactor);
        var adminGuidanceTool = new WindowsAdminGuidanceTool(historyRedactor);
        var liveHistory = hardwareHistory ?? new NoHardwareHistory();
        var offeredKinds = OfferedKindsFor(gpuOffered);
        var offeredList = string.Join(", ", offeredKinds.Select(static k => k.ToString().ToLowerInvariant()));
        var offeredEnum = string.Join(",", offeredKinds.Select(static k => "\"" + k.ToString().ToLowerInvariant() + "\""));
        All =
        [
            new(
                "get_system_summary",
                "System summary",
                "Current whole-PC numbers (CPU, memory, GPU, disks, network), evidence-backed observations about what may be slowing the PC, and the heaviest processes. Takes about one second.",
                Schema("{}"),
                true,
                async (args, ct) =>
                {
                    _ = new ToolArgs(args);
                    return PcMieruJson.ToNode(await insights.GetSystemSummaryAsync(ct).ConfigureAwait(false));
                }),
            new(
                "list_processes",
                "List processes",
                "List running processes sorted by cpu, mem, io, gpu or name. CPU needs a short sampling window, so the call takes about one second. Process names are data from the PC.",
                Schema("""
                    {"sort":{"type":"string","enum":["cpu","mem","io","gpu","name"],"default":"cpu","description":"Process sort order. Default cpu."},
                     "top":{"type":"integer","minimum":1,"maximum":200,"default":20,"description":"Maximum processes. Default 20."},
                     "filter":{"type":"string","maxLength":128,"description":"Case-insensitive part of the process name"}}
                    """),
                true,
                async (args, ct) =>
                {
                    var a = new ToolArgs(args, "sort", "top", "filter");
                    var query = new ProcessQuery(
                        a.Enum<ProcessSort>("sort") ?? ProcessSort.Cpu,
                        (int)(a.Integer("top", 1, MaxTop) ?? 20),
                        a.Text("filter", MaxFilterLength));
                    return PcMieruJson.ToNode(await insights.ListProcessesAsync(query, ct).ConfigureAwait(false));
                }),
            new(
                "get_process",
                "Process details",
                "Details of one process by PID: path, publisher, signature, parent and services. The command line is redacted unless the server was started with --no-redact.",
                Schema("""{"pid":{"type":"integer","minimum":0,"maximum":4294967295,"description":"Required process ID."}}""", "pid"),
                true,
                async (args, ct) =>
                {
                    var a = new ToolArgs(args, "pid");
                    var pid = a.Integer("pid", 0, uint.MaxValue) ?? throw new ToolException("argument 'pid' is required");
                    var detail = await insights.GetProcessAsync((uint)pid, ct).ConfigureAwait(false);
                    return detail is null ? throw new ToolException($"no running process has PID {pid}") : PcMieruJson.ToNode(detail);
                }),
            new(
                "get_hardware",
                "Hardware",
                "PC part information: CPU, memory, motherboard, GPU, storage, network, display, audio, USB, battery, OS. Every value carries a status and its source; a missing value is never zero.",
                Schema("""{"category":{"type":"string","enum":["all","cpu","memory","board","gpu","storage","network","display","audio","usb","battery","os"],"default":"all","description":"Hardware category. Default all."}}"""),
                false,
                async (args, ct) =>
                {
                    var a = new ToolArgs(args, "category");
                    var category = a.Enum<HardwareCategory>("category") ?? HardwareCategory.All;
                    // The redactor learns the serials from the tree it hides. A narrowed tree has only one category's, so a serial of another
                    // category copied into this one would stay: the serials of the categories that hold one are read too, started together with
                    // the asked one (not all of them: the gpu read waits for the sensor host, about a second). The provider keeps what it read,
                    // so a later call costs nothing. --no-redact hides nothing, so it reads nothing extra. A read that fails or runs past the limit
                    // does not fail the call: the text values of the answer are hidden whole and the answer says so (the same way as the
                    // hardware details: hide, do not guess).
                    var extra = redactionEnabled && category != HardwareCategory.All
                        ? ReadOtherSerialsAsync(insights, category, serialReadLimit ?? SerialReadLimit, ct)
                        : null;
                    var node = PcMieruJson.ToNode(await insights.GetHardwareAsync(category, ct).ConfigureAwait(false));
                    if (extra is null)
                    {
                        return node;
                    }

                    var others = await extra.ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (node is not null)
                    {
                        if (others.Failed.Count == 0)
                        {
                            SerialMatcher.WithSerialsFrom(node, others.Sources);
                        }
                        else
                        {
                            HideTextValues(node);
                            if (node is JsonObject answer)
                            {
                                answer[SerialNoteKey] = SerialNote(others.Failed);
                            }
                        }
                    }

                    return node;
                }),
            new(
                HardwareDetailsTool.Name,
                "Hardware details",
                "Detailed CPU, memory, motherboard and GPU information. Static is the default; live takes one observation of CPU or GPU. Page the list or select a deviceId from this connection. Always redacted.",
                HardwareDetailsTool.InputSchema(),
                true,
                args => HardwareDetailsTool.Prepare(hardwareDetails, args)),
            new(
                DisplayProtectionTool.Name,
                "Display protection",
                "Observe HDCP evidence on up to 16 current display routes and report PC-wide PlayReady hardware DRM capability. A displayId from this connection selects one route. A route on an indirect output (Miracast, DisplayLink and the like) reports reason indirectOutput, because HDCP cannot be read there (accessDenied if reading its name is denied). Always redacted.",
                DisplayProtectionTool.InputSchema(),
                true,
                displayTool.Prepare),
            new(
                "get_storage_health",
                "Storage health",
                "SMART and NVMe health of each drive. A drive that cannot be read without administrator rights is reported as denied; no elevation prompt is ever shown.",
                Schema("{}"),
                false,
                async (args, ct) =>
                {
                    _ = new ToolArgs(args);
                    return PcMieruJson.ToNode(await insights.GetStorageHealthAsync(ct).ConfigureAwait(false));
                }),
            new(
                "diagnose",
                "Diagnose",
                "Observe the PC for the given number of seconds (1 to 30) and return observations and the heaviest processes. Only one observation runs at a time.",
                Schema("""{"duration":{"type":"integer","minimum":1,"maximum":30,"default":5,"description":"Seconds"}}"""),
                true,
                async (args, ct) =>
                {
                    var a = new ToolArgs(args, "duration");
                    var seconds = a.Integer("duration", 1, MaxDurationSec, clamp: true) ?? 5;
                    return PcMieruJson.ToNode(await insights.DiagnoseAsync(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false));
                }),
            new(
                "get_report",
                "Diagnostic report",
                "The full diagnostic report (summary, observations, hardware, storage health) with personal data redacted. Observes for the given number of seconds (0 to 30).",
                Schema("""{"duration":{"type":"integer","minimum":0,"maximum":30,"default":5,"description":"Seconds"}}"""),
                true,
                async (args, ct) =>
                {
                    var a = new ToolArgs(args, "duration");
                    var seconds = (int)(a.Integer("duration", 0, MaxDurationSec, clamp: true) ?? 5);
                    return PcMieruJson.ToNode(await insights.GetReportAsync(new ReportOptions(seconds), ct).ConfigureAwait(false));
                }),
            new(
                "get_check_history",
                "Check history",
                "Results of the PC checks (" + offeredList + ") that were run and saved on this PC, newest first. With kind and limit (default 20, 1 to 200) it lists summaries; with runId it returns the saved result of that one run. Reads saved results only: it never starts a check and never shows an elevation prompt.",
                Schema("""
                    {"kind":{"type":"string","enum":[KINDS],"description":"Only this kind of check"},
                     "limit":{"type":"integer","minimum":1,"maximum":200,"default":20,"description":"Maximum saved runs. Default 20; omit with runId."},
                     "runId":{"type":"string","description":"The runId of one saved run (use it alone)"}}
                    """.Replace("KINDS", offeredEnum, StringComparison.Ordinal)),
                false,
                (args, ct) => CheckHistoryAsync(history, historyRedactor, offeredKinds, offeredList, args, ct)),
            new(
                "get_parts_life",
                "Parts Life",
                "The Parts Life game inside PC Mieru, as its window shows it: the level of each part that has saved experience (not the board roster), how far the story has gone, the adventure (gold, current journey), when it was last saved, and whether a save of the old app is still there (the window asks before carrying it over). Reads the saved file only: it never opens the window, never carries anything over and never changes the save. A save that is missing, damaged, in use or from a newer version is reported, not an error.",
                Schema("{}"),
                false,
                async (args, ct) =>
                {
                    _ = new ToolArgs(args);
                    return PartyViewJson.ToNode(await partyView.ReadAsync(ct).ConfigureAwait(false));
                }),
            new(
                "get_hardware_history",
                "Hardware history",
                "The live values of one CPU or GPU metric this MCP session has already observed (recorded only while an observeSec above 0 call of this tool observes the series; get_hardware_details does not record into it), as a series of points oldest first, at most 120 seconds back and 60 points. "
                + "category (cpu or gpu), deviceId (an id this history gave: cpu, or gpu-1, gpu-2 ... in the order this session first saw the GPUs; ids from get_hardware_details are not valid here) and metric are required. "
                + "CPU metrics: effectiveClockMhz, packagePowerWatts. GPU metrics: graphicsClockMhz, memoryClockMhz, dedicatedUsedBytes, fanTargetRpm, fanActualRpm, powerWatts, temperatureCelsius, hotspotCelsius. "
                + "windowSec (default 120) is how far back, limit (default 30) how many of the newest points. observeSec 0 (default) samples nothing and returns what is there; 1 to 30 observes this one series for that long (one point every two seconds) and then returns its newest points. "
                + "Points keep their status (a value that was not collected is a point without a value); a gap, a change of source or a restart of the sensor child starts a new segment, and no difference should be taken across one. A device that is no longer in the current configuration answers gone. Reads the memory of this process only: nothing is written and nothing is kept after the server ends.",
                Schema("""
                    {"category":{"type":"string","enum":["cpu","gpu"],"description":"The kind of part"},
                     "deviceId":{"type":"string","maxLength":64,"description":"The id of the device as this session names it"},
                     "metric":{"type":"string","enum":[METRICS],"description":"The metric of the series"},
                     "windowSec":{"type":"integer","minimum":1,"maximum":120,"default":120,"description":"Seconds back from now"},
                     "limit":{"type":"integer","minimum":1,"maximum":60,"default":30,"description":"The newest points to return"},
                     "observeSec":{"type":"integer","minimum":0,"maximum":30,"default":0,"description":"Seconds to observe this series first (0: none)"}}
                    """.Replace("METRICS", HistoryMetricEnum, StringComparison.Ordinal), "category", "deviceId", "metric"),
                true,
                (args, ct) => HardwareHistoryAsync(liveHistory, historyRedactor, args, ct)),
            new(
                WindowsCrashTimelineTool.Name,
                "Windows crash timeline",
                "Read recent Windows crash records and nearby update, device, service and WHEA hardware-error events (class only). Restarts carry yes/no power-button flags. Nearness in time does not establish a cause. Always redacted. Pass completeFromUtc as endUtc to read older history; boundary rows may repeat.",
                WindowsCrashTimelineTool.InputSchema(),
                true,
                timelineTool.Prepare),
            new(
                WindowsReliabilityTool.Name,
                "Windows reliability",
                "Read recent Windows reliability records and the stability index reported by Windows. Always redacted. Pass completeFromUtc as endUtc to continue reading older history. Rows at the boundary timestamp may repeat. Use to see stability trends over time.",
                WindowsReliabilityTool.InputSchema(),
                true,
                reliabilityTool.Prepare),
            new(
                WindowsFailuresTool.Name,
                "Windows failures",
                "Read Windows service, driver or update failures and matching current states. Driver results include INF dates and age. Always redacted. Pass completeFromUtc as endUtc to continue reading older history. Rows at the boundary timestamp may repeat. Use to investigate recurring Windows failures.",
                WindowsFailuresTool.InputSchema(),
                true,
                failuresTool.Prepare),
            new(
                WindowsBootDurationsTool.Name,
                "Windows boot and shutdown durations",
                "Read recent Windows boot and shutdown duration events in milliseconds. Always redacted. Pass completeFromUtc as endUtc to continue reading older history. Rows at the boundary timestamp may repeat. Use to investigate slow boots or shutdowns.",
                WindowsBootDurationsTool.InputSchema(),
                true,
                bootDurationsTool.Prepare),
            new(
                WindowsStartupTool.Name,
                "Windows startup and scheduled tasks",
                "Read startup locations or visible scheduled task states, times and result codes. Always redacted. Use to see what runs at sign-in or inspect scheduled task results.",
                WindowsStartupTool.InputSchema(),
                true,
                startupTool.Prepare),
            new(
                WindowsDefenderTool.Name,
                "Windows Defender status and detections",
                "Read Defender protection and signature status, detection history, or detection and action events. Always redacted. Pass completeFromUtc as endUtc to continue reading older history. Rows at the boundary timestamp may repeat. Use to check protection health or investigate a detection.",
                WindowsDefenderTool.InputSchema(),
                true,
                defenderTool.Prepare),
            new(
                WindowsAdminGuidanceTool.Name,
                "Windows administrator guidance",
                "Read fixed Windows administrator guidance for local manual use. Use when a diagnostic source requires administrator access.",
                WindowsAdminGuidanceTool.InputSchema(),
                false,
                adminGuidanceTool.Prepare),
        ];
    }

    // The kinds a caller may name in get_check_history (DESIGN-D §2): every kind, minus gpu if the gate were closed. A saved gpu result is still
    // returned by runId and in the list without a kind; only the name is not offered or accepted as a filter.
    private static CheckKind[] OfferedKindsFor(bool gpuOffered)
    {
        // Built from the kinds the checks know, in the order of CheckFeatures.OfferedKinds, so that a test can reach the closed surface (gpuOffered
        // false) as well as the open one while the product's own gate is open.
        List<CheckKind> kinds = [.. CheckFeatures.OfferedKinds.Where(static k => k != CheckKind.Gpu)];
        if (gpuOffered)
        {
            kinds.Add(CheckKind.Gpu);
        }

        return [.. kinds];
    }

    /// <summary>How long get_hardware waits for the extra reads of the serials. A read that does not stop when asked cannot be cancelled, so it is left behind.</summary>
    internal static readonly TimeSpan SerialReadLimit = TimeSpan.FromSeconds(8);

    /// <summary>The key of the note get_hardware adds when it could not read the serials of the other categories.</summary>
    internal const string SerialNoteKey = "redactionNote";

    internal static string SerialNote(IReadOnlyList<HardwareCategory> failed) =>
        "Every text value of this answer is hidden: the serial numbers of the other hardware categories ("
        + string.Join(", ", failed.Select(static c => c.ToString().ToLowerInvariant()))
        + ") could not be read, so a copy of one could not be found. Call again.";

    /// <summary>
    /// Reads the categories that hold a serial, other than <paramref name="category"/>, together. Never throws: a failed, cancelled or slow read is said
    /// in the list of those that failed. The read is not asked to stop at the limit: the task is left to finish by itself.
    /// </summary>
    private static async Task<(JsonArray Sources, IReadOnlyList<HardwareCategory> Failed)> ReadOtherSerialsAsync(
        IReadOnlyInsights insights, HardwareCategory category, TimeSpan limit, CancellationToken ct)
    {
        var others = SerialMatcher.HardwareSerialCategories.Where(c => c != category).ToArray();
        var reads = others.Select(c => ReadOneAsync(c)).ToArray();
        var done = await Task.WhenAll(reads).ConfigureAwait(false);
        var sources = new JsonArray();
        var failed = new List<HardwareCategory>();
        for (var i = 0; i < others.Length; i++)
        {
            if (done[i] is { } node)
            {
                sources.Add(node);
            }
            else
            {
                failed.Add(others[i]);
            }
        }

        return (sources, failed);

        async Task<JsonNode?> ReadOneAsync(HardwareCategory other)
        {
            try
            {
                // started on the pool so that a read that blocks before it returns a task cannot hold up the asked category
                var read = Task.Run(() => insights.GetHardwareAsync(other, ct), CancellationToken.None);
                return PcMieruJson.ToNode(await read.WaitAsync(limit, ct).ConfigureAwait(false));
            }
            catch (Exception)
            {
                // an exception message can carry the serial itself: it is not kept, only that this category could not be read
                // (the caller's own cancellation is looked at after, where the answer is made)
                return null;
            }
        }
    }

    /// <summary>Every text value of the tree (anything that is written as a JSON string: a date and a name of a state too) replaced by the placeholder. Keys, numbers, flags and the shape stay.</summary>
    private static void HideTextValues(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var (key, child) in members.ToArray())
                {
                    if (child is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String)
                    {
                        members[key] = SimpleRedactor.Placeholder;
                    }
                    else
                    {
                        HideTextValues(child);
                    }
                }

                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String)
                    {
                        items[i] = SimpleRedactor.Placeholder;
                    }
                    else
                    {
                        HideTextValues(items[i]);
                    }
                }

                break;
        }
    }

    public IReadOnlyList<McpTool> All { get; }

    /// <summary>
    /// The history tool. A list is the same summary the CLI prints (<c>{ "entries": [...], "warnings": [...] }</c>, newest first); a
    /// <c>runId</c> is the saved <c>pcm-check/1</c> result as <c>{ "result": ... }</c>. A run that is not there and a run whose file cannot be
    /// read are different tool errors: "not found" is only said when no file carries that ID, and an unreadable file says why
    /// (its warning code), so a model never takes a locked or damaged result for a missing one. Everything returned, text included, goes
    /// through <paramref name="redactor"/> whatever the server's own redaction setting is.
    /// </summary>
    private static async Task<JsonNode?> CheckHistoryAsync(IReadOnlyCheckHistory history, IRedactor redactor, CheckKind[] offeredKinds, string offeredList, JsonNode? args, CancellationToken ct)
    {
        var a = new ToolArgs(args, "kind", "limit", "runId");
        var runIdText = a.Text("runId", 64);
        var kind = a.Enum<CheckKind>("kind");
        if (kind is { } named && !offeredKinds.Contains(named))
        {
            throw new ToolException($"argument 'kind' must be one of {offeredList}");
        }

        var limit = a.Integer("limit", 1, CheckHistoryQuery.McpMaxLimit);
        try
        {
            if (runIdText is not null)
            {
                if (kind is not null || limit is not null)
                {
                    throw new ToolException("argument 'runId' is used alone: do not combine it with 'kind' or 'limit'");
                }

                // Only the two spellings the result files use ("D" with dashes, "N" without), in either case. Guid.TryParse would also take
                // braces, parentheses and the hexadecimal "X" form, which no file name or listing ever shows.
                if (!Guid.TryParseExact(runIdText, "D", out var runId) && !Guid.TryParseExact(runIdText, "N", out runId))
                {
                    throw new ToolException("argument 'runId' must be the UUID of a saved run (with or without dashes)");
                }

                var found = await history.GetAsync(runId, ct).ConfigureAwait(false);
                switch (found.Status)
                {
                    case CheckHistoryGetStatus.Found:
                        return redactor.RedactJson(new JsonObject { ["result"] = JsonNode.Parse(CheckJson.Serialize(found.Result!)) });
                    case CheckHistoryGetStatus.Unreadable:
                        throw new ToolException($"the saved result of this run exists but cannot be read now ({found.WarningCode}): {UnreadableHint(found.WarningCode)}; it is not missing");
                    default:
                        throw new ToolException("not found: no saved check has this runId");
                }
            }

            var page = await history.ListAsync(CheckHistoryQuery.ForMcp(kind, (int?)limit), ct).ConfigureAwait(false);
            return redactor.RedactJson(JsonNode.Parse(CheckJson.SerializeHistory(page)));
        }
        catch (CheckHistoryFolderException ex)
        {
            throw new ToolException(redactor.RedactText("the check history folder cannot be read: " + ex.Message));
        }
        catch (Exception ex) when (ex is not (ToolException or OperationCanceledException or OutOfMemoryException))
        {
            // Anything else from the history (a fault of the reader, an I/O error with a path in its message) would reach the server's catch-all
            // and be redacted only by the server's own setting. This tool's text is always redacted, and carries the type of the fault only.
            throw new ToolException(redactor.RedactText(ex.GetType().Name));
        }
    }

    /// <summary>
    /// <c>get_hardware_history</c> (SPEC-1208 §5.2). The three names are required and checked against the fixed lists before anything is read;
    /// the numbers are refused, not clamped, outside their ranges. With observeSec the history observes the one series (it holds the server's
    /// observation slot like the other observing tools, so two observations never run at once) and then reads it; without, it only reads.
    /// The answer is the fixed shape of <see cref="HardwareHistoryJson"/>, always redacted, and never more than
    /// <see cref="HardwareHistoryJson.MaxContentBytes"/> of UTF-8: a larger one is refused with the arguments that make it smaller, so that no
    /// point is ever cut in the middle. Everything returned, error text included, goes through <paramref name="redactor"/>.
    /// </summary>
    private static async Task<JsonNode?> HardwareHistoryAsync(IReadOnlyHardwareHistory hardwareHistory, IRedactor redactor, JsonNode? args, CancellationToken ct)
    {
        var a = new ToolArgs(args, "category", "deviceId", "metric", "windowSec", "limit", "observeSec");
        var category = a.Enum<HardwareHistoryCategory>("category") ?? throw new ToolException("argument 'category' is required: cpu or gpu");
        var deviceId = a.Text("deviceId", HardwareDeviceId.MaxChars) ?? throw new ToolException("argument 'deviceId' is required: the id of the device as this session names it");
        if (!HardwareDeviceId.IsValid(deviceId))
        {
            throw new ToolException("argument 'deviceId' must be 1 to 64 ASCII letters, digits, ':', '_', '.' or '-'");
        }

        var metric = a.Text("metric", HardwareHistoryMetrics.MaxMetricChars) ?? throw new ToolException("argument 'metric' is required");
        if (!HardwareHistoryMetrics.IsAllowed(category, metric))
        {
            var allowed = string.Join(", ", HardwareHistoryMetrics.For(category));
            throw new ToolException($"argument 'metric' must be one of {allowed} for category {category.ToString().ToLowerInvariant()}");
        }

        var windowSec = (int)(a.Integer("windowSec", 1, MaxHistoryWindowSec) ?? MaxHistoryWindowSec);
        var limit = (int)(a.Integer("limit", 1, MaxHistoryLimit) ?? DefaultHistoryLimit);
        var observeSec = (int)(a.Integer("observeSec", 0, MaxHistoryObserveSec) ?? 0);
        var query = new HardwareHistoryQuery(new HardwareSeriesKey(category, deviceId, metric), TimeSpan.FromSeconds(windowSec), limit);
        try
        {
            var series = observeSec > 0
                ? await hardwareHistory.ObserveAsync(query, TimeSpan.FromSeconds(observeSec), ct).ConfigureAwait(false)
                : await hardwareHistory.ReadAsync(query, ct).ConfigureAwait(false);
            var node = redactor.RedactJson(HardwareHistoryJson.ToNode(series));
            var bytes = node is null ? 0 : HardwareHistoryJson.Utf8Bytes(node);
            if (bytes > HardwareHistoryJson.MaxContentBytes)
            {
                // The shape is fixed and the points are whole or absent: the only way to a smaller answer is fewer points.
                throw new ToolException($"the answer would be {bytes} bytes, more than the {HardwareHistoryJson.MaxContentBytes} this tool returns; ask again with a smaller 'limit' (it was {limit}) or a shorter 'windowSec' (it was {windowSec})");
            }

            return node;
        }
        catch (Exception ex) when (ex is not (ToolException or OperationCanceledException or OutOfMemoryException))
        {
            // A fault of the live source or the store would reach the server's catch-all and be redacted only by the server's own setting.
            // This tool's text is always redacted, and never carries the text of a driver or Windows error (the type of the fault only).
            throw new ToolException(redactor.RedactText(ex.GetType().Name));
        }
    }

    // What to tell the model about a run whose file exists but cannot be read now, by the reason the history gave. The code stays in the text.
    private static string UnreadableHint(string? warningCode) => warningCode switch
    {
        CheckHistoryWarningCodes.Locked => "in use, try again later",
        CheckHistoryWarningCodes.Unreadable or CheckHistoryWarningCodes.QuarantineFailed => "the file is damaged; `pcmi check history` moves it aside",
        CheckHistoryWarningCodes.Quarantined => "the file was damaged and has been moved aside",
        CheckHistoryWarningCodes.FutureFormat => "written by a newer version",
        CheckHistoryWarningCodes.AccessDenied => "access to the file is denied",
        CheckHistoryWarningCodes.ReadFailed => "reading the file failed, try again later",
        _ => "try again later",
    };

    public McpTool? Find(string name) => All.FirstOrDefault(t => t.Name == name);

    private static JsonObject Schema(string properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = JsonNode.Parse(properties),
            ["additionalProperties"] = false,
        };
        if (required.Length > 0)
        {
            schema["required"] = new JsonArray(required.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
        }

        return schema;
    }
}

/// <summary>Validates tool arguments: unknown names, wrong types and out-of-range values are refused, not guessed.</summary>
internal sealed class ToolArgs
{
    private readonly JsonObject _args;

    public ToolArgs(JsonNode? node, params string[] allowed)
    {
        _args = node switch
        {
            null => [],
            JsonObject obj => obj,
            _ => throw new ToolException("arguments must be an object"),
        };
        foreach (var (key, _) in _args)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw new ToolException($"unknown argument '{Clip(key)}'");
            }
        }
    }

    public long? Integer(string name, long min, long max, bool clamp = false)
    {
        if (!_args.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<double>(out var number) || !double.IsFinite(number) || number != Math.Floor(number))
        {
            throw new ToolException($"argument '{name}' must be an integer");
        }

        if (number < min || number > max)
        {
            return clamp ? (long)Math.Clamp(number, min, max) : throw new ToolException($"argument '{name}' must be from {min} to {max}");
        }

        return (long)number;
    }

    public string? Text(string name, int maxLength)
    {
        if (!_args.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new ToolException($"argument '{name}' must be a string");
        }

        return text.Length <= maxLength ? text : throw new ToolException($"argument '{name}' is longer than {maxLength} characters");
    }

    public T? Enum<T>(string name)
        where T : struct, Enum
    {
        var text = Text(name, 32);
        if (text is null)
        {
            return null;
        }

        foreach (var candidate in System.Enum.GetValues<T>())
        {
            if (string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new ToolException($"argument '{name}' must be one of {string.Join(", ", System.Enum.GetNames<T>().Select(n => n.ToLowerInvariant()))}");
    }

    private static string Clip(string text) => text.Length <= 40 ? text : text[..40] + "...";
}

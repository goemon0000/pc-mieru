using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.TestSupport;

/// <summary>What an output does with a value: the serial's copy is gone from it, it is still there, or the output never prints that field.</summary>
internal enum RedactionVerdict
{
    Hidden,
    Kept,
    NotShown,
}

/// <summary>Where the machine's serial number is written (the same machine, whichever output reads it).</summary>
internal enum SerialOwner
{
    System,
    Board,
    Memory,
    Storage,
    Monitor,
}

/// <summary>
/// One synthetic machine: <see cref="Serial"/> is the serial of <see cref="Owner"/>, <see cref="Value"/> is written into <see cref="Field"/>,
/// and the verdicts say what each output must do with it. The same table is read by the report (JSON and Markdown), the MCP
/// get_hardware_details, the MCP get_hardware (asked for the one category the field is in) and the GUI text copy, so a rule that one route
/// lacks makes its test red. <see cref="Exception"/> is set where the
/// routes are KNOWN to disagree (and says why); a row without it must have one verdict for every output that prints the field.
/// </summary>
internal sealed record RedactionCase(
    string Name,
    SerialOwner Owner,
    string Serial,
    string Field,
    string Value,
    string Probe,
    RedactionVerdict Json,
    RedactionVerdict Markdown,
    RedactionVerdict Mcp,
    RedactionVerdict Gui,
    RedactionVerdict McpGet,
    string? Exception = null)
{
    public override string ToString() => Name;

    /// <summary>The verdicts of the outputs that print the field.</summary>
    public IEnumerable<RedactionVerdict> Shown => new[] { Json, Markdown, Mcp, Gui, McpGet }.Where(v => v != RedactionVerdict.NotShown);
}

internal static class RedactionCases
{
    public const string NeutralValue = "Neutral Model N1";

    public const string BoardProduct = "board.product";
    public const string Sku = "system.skuNumber";
    public const string Version = "system.version";
    public const string Family = "system.family";
    public const string ChassisVersion = "chassis.version";
    public const string MemoryPart = "memory.partNumber";

    private const string StorageExceptionNote =
        "get_hardware_details has only the serials of the firmware table (SMBIOS types 1, 2, 3, 4, 17): a storage or monitor serial is not an echo source there (docs/REDACTION.md, limits)";

    private static RedactionCase Row(string name, SerialOwner owner, string serial, string field, string value, string probe,
        RedactionVerdict json, RedactionVerdict markdown, RedactionVerdict mcp, RedactionVerdict gui, string? exception = null) =>
        // get_hardware asked for one category hides what the whole-machine report hides: its serials come from the whole machine, not from the one category
        new(name, owner, serial, field, value, probe, json, markdown, mcp, gui, json, exception);

    private static RedactionCase Product(string name, SerialOwner owner, string serial, string value, string probe,
        RedactionVerdict verdict, string? note = null) =>
        Row(name, owner, serial, BoardProduct, value, probe, verdict, verdict, verdict, verdict, note);

    private static IEnumerable<RedactionCase> OtherFields(string field)
    {
        // The four other fields are in the report JSON and the GUI copy (the tree rows), not in the Markdown and not in the MCP detail.
        static RedactionCase Row(string name, SerialOwner owner, string serial, string field, string value, string probe, RedactionVerdict verdict) =>
            RedactionCases.Row(name + " in " + field, owner, serial, field, value, probe, verdict, RedactionVerdict.NotShown, RedactionVerdict.NotShown, verdict);

        yield return Row("letters-only serial as the whole value", SerialOwner.Board, "ZQKMXPWRTV", field, "ZQKMXPWRTV", "ZQKMXPWRTV", RedactionVerdict.Hidden);
        yield return Row("serial with digits as the whole value", SerialOwner.System, "ZQ7KMXPWRTV", field, "ZQ7KMXPWRTV", "ZQ7KMXPWRTV", RedactionVerdict.Hidden);
        yield return Row("serial with digits inside the text", SerialOwner.System, "ZQ7KMXPWRTV", field, "Rev ZQ7KMXPWRTV b", "ZQ7KMXPWRTV", RedactionVerdict.Hidden);
        yield return Row("serial-shaped word, no serial to compare", SerialOwner.Board, "Q1W2E3R4T5Y6", field, "PF2ABCDE", "PF2ABCDE", RedactionVerdict.Hidden);
        yield return Row("model name", SerialOwner.Board, "Q1W2E3R4T5Y6", field, "Z840 Workstation", "Z840 Workstation", RedactionVerdict.Kept);
        yield return Row("default string", SerialOwner.Board, "Default string", field, "Default string", "Default string", RedactionVerdict.Kept);
    }

    private static IEnumerable<RedactionCase> MemoryPartRows()
    {
        static RedactionCase Row(string name, SerialOwner owner, string serial, string value, string probe, RedactionVerdict verdict) =>
            RedactionCases.Row(name + " in " + MemoryPart, owner, serial, MemoryPart, value, probe, verdict, RedactionVerdict.NotShown, RedactionVerdict.NotShown, verdict);

        yield return Row("board serial with digits inside the part number", SerialOwner.Board, "BRD4Q7W2E9R", "FK5600 BRD4Q7W2E9R", "BRD4Q7W2E9R", RedactionVerdict.Hidden);
        yield return Row("system serial with digits as the whole part number", SerialOwner.System, "SYS8K3M5P2X", "SYS8K3M5P2X", "SYS8K3M5P2X", RedactionVerdict.Hidden);
        yield return Row("storage serial with digits inside the part number", SerialOwner.Storage, "STG9X7K2M4P", "FK5600 STG9X7K2M4P", "STG9X7K2M4P", RedactionVerdict.Hidden);
        yield return Row("part number of the module", SerialOwner.Board, "BRD4Q7W2E9R", "FK5600-32G-01", "FK5600-32G-01", RedactionVerdict.Kept);
    }

    public static IReadOnlyList<RedactionCase> All { get; } =
    [
        Product("serial with digits as the whole product", SerialOwner.System, "ZQ7KMXPWRTV", "ZQ7KMXPWRTV", "ZQ7KMXPWRTV", RedactionVerdict.Hidden),
        Product("serial with digits inside the product", SerialOwner.Board, "ZQ7KMXPWRTV", "Board ZQ7KMXPWRTV", "ZQ7KMXPWRTV", RedactionVerdict.Hidden),
        Product("letters-only serial as the whole product, written with hyphens", SerialOwner.Board, "ZQKMXPWRTV", "zqk-mxp-wrtv", "zqk-mxp-wrtv", RedactionVerdict.Hidden),
        Product("letters-only serial as the whole product, system owner", SerialOwner.System, "ZQKMXPWRTV", "ZQKMXPWRTV", "ZQKMXPWRTV", RedactionVerdict.Hidden),
        Product("letters-only serial as the whole product, memory owner", SerialOwner.Memory, "ZQKMXPWRTV", "ZQKMXPWRTV", "ZQKMXPWRTV", RedactionVerdict.Hidden),
        Product("letters-only serial inside the product", SerialOwner.Memory, "ZQKMXPWRTV", "Board ZQKMXPWRTV", "ZQKMXPWRTV", RedactionVerdict.Kept),
        Product("maker name as the serial and the product", SerialOwner.System, "Kingston", "Kingston", "Kingston", RedactionVerdict.Kept),
        // the MCP detail never prints "Default string" (observed: neither plain nor redacted page has it; Probe.cs lists it among the OEM placeholders)
        Row("Default string as the serial and the product", SerialOwner.Board, "Default string", BoardProduct, "Default string", "Default string",
            RedactionVerdict.Kept, RedactionVerdict.Kept, RedactionVerdict.NotShown, RedactionVerdict.Kept),
        Product("a serial shorter than 6 as the product", SerialOwner.System, "ABCDE", "ABCDE", "ABCDE", RedactionVerdict.Kept),
        Product("model name with another machine's serial", SerialOwner.System, "ZQ7KMXPWRTV", "ROG STRIX X670E-F", "ROG STRIX X670E-F", RedactionVerdict.Kept),

        // KNOWN EXCEPTIONS: the report and the GUI copy hold every serial of the machine, the MCP detail only those of the firmware table.
        Row("storage serial with digits inside the product", SerialOwner.Storage, "STG9X7K2M4P", BoardProduct, "Board STG9X7K2M4P", "STG9X7K2M4P",
            RedactionVerdict.Hidden, RedactionVerdict.Hidden, RedactionVerdict.Kept, RedactionVerdict.Hidden, StorageExceptionNote),
        Row("monitor serial with digits inside the product", SerialOwner.Monitor, "MON5Q8W2E7R", BoardProduct, "Board MON5Q8W2E7R", "MON5Q8W2E7R",
            RedactionVerdict.Hidden, RedactionVerdict.Hidden, RedactionVerdict.Kept, RedactionVerdict.Hidden, StorageExceptionNote),
        Row("storage serial of letters only as the whole product", SerialOwner.Storage, "ZQKMXPWRTV", BoardProduct, "ZQKMXPWRTV", "ZQKMXPWRTV",
            RedactionVerdict.Hidden, RedactionVerdict.Hidden, RedactionVerdict.Kept, RedactionVerdict.Hidden, StorageExceptionNote),

        // memory.partNumber: the MCP detail prints it too, and tests it with the firmware table (McpHardwareDetailsEchoTests); here it is the
        // report, the GUI copy and get_hardware category=memory, whose own tree has no board serial.
        .. MemoryPartRows(),

        .. OtherFields(Sku),
        .. OtherFields(Version),
        .. OtherFields(Family),
        .. OtherFields(ChassisVersion),
    ];

    public static RedactionCase Get(string name) => All.Single(c => c.Name == name);

    public static IEnumerable<object[]> Names => All.Select(c => new object[] { c.Name });

    private static Value<string> Ok(string text) => Value.Ok(text, "test");

    /// <summary>The hardware of <paramref name="hardware"/> with the case written into it: the owner's serial and the value in the field.</summary>
    public static HardwareInfo Apply(HardwareInfo hardware, RedactionCase c, string? value = null)
    {
        value ??= c.Value;
        var board = hardware.Board.Data!;
        var details = board.Details ?? new BoardDetails(
            new SystemIdentity(Ok("Maker"), Ok("Product"), Ok("Family"), Ok("SKU"), Ok("1"), Ok("")),
            new ChassisIdentity(Ok("Desktop"), Ok("Maker"), Ok("1"), Ok("")),
            Ok("3.4"), Value.Ok(16L, "test"), Ok("1.0"));
        var system = details.System;
        var chassis = details.Chassis;

        switch (c.Field)
        {
            case BoardProduct: board = board with { Product = Ok(value) }; break;
            case Sku: system = system with { SkuNumber = Ok(value) }; break;
            case Version: system = system with { Version = Ok(value) }; break;
            case Family: system = system with { Family = Ok(value) }; break;
            case ChassisVersion: chassis = chassis with { Version = Ok(value) }; break;
            case MemoryPart: break; // written below, with the memory
            default: throw new ArgumentOutOfRangeException(nameof(c), c.Field);
        }

        switch (c.Owner)
        {
            case SerialOwner.System: system = system with { SerialNumber = Ok(c.Serial) }; break;
            case SerialOwner.Board: board = board with { SerialNumber = Ok(c.Serial) }; break;
        }

        hardware = hardware with { Board = Value.Ok(board with { Details = details with { System = system, Chassis = chassis } }, "test") };
        if (c.Field == MemoryPart)
        {
            hardware = hardware with
            {
                Memory = Value.Ok(hardware.Memory.Data! with
                {
                    Modules = hardware.Memory.Data!.Modules.Select((m, i) => i == 0 ? m with { PartNumber = Ok(value) } : m).ToList(),
                }, "test"),
            };
        }

        switch (c.Owner)
        {
            case SerialOwner.Memory:
                hardware = hardware with
                {
                    Memory = Value.Ok(hardware.Memory.Data! with
                    {
                        Modules = hardware.Memory.Data!.Modules.Select((m, i) => i == 0 ? m with { SerialNumber = Ok(c.Serial) } : m).ToList(),
                    }, "test"),
                };
                break;
            case SerialOwner.Storage:
                hardware = hardware with
                {
                    Storage = Value.Ok<IReadOnlyList<StorageDevice>>(
                        hardware.Storage.Data!.Select((s, i) => i == 0 ? s with { SerialNumber = Ok(c.Serial) } : s).ToList(), "test"),
                };
                break;
            case SerialOwner.Monitor:
                hardware = hardware with
                {
                    Displays = Value.Ok<IReadOnlyList<DisplayDevice>>(hardware.Displays.Data!.Select((d, i) => i == 0
                        ? d with
                        {
                            Details = new DisplayDetails(
                                Ok("MONITOR\\FAKE1234"), Value.Ok(0x1234, "test"), Ok(c.Serial), Ok("1.4"), Value.Ok(true, "test"), Value.Ok(1, "test"), Value.Ok(27.0, "test"),
                                Ok("Digital"), Value.Ok(8, "test"), Ok("Monitor X"), Value.Ok(48.0, "test"), Value.Ok(165.0, "test"), Value.Ok(false, "test"), Value.Ok(false, "test"), Value.Ok(0, "test")),
                        }
                        : d).ToList(), "test"),
                };
                break;
        }

        return hardware;
    }

    /// <summary>
    /// What <c>get_hardware</c> gets back when asked for <paramref name="category"/> only: the fake machine's data of that category, the
    /// serial-bearing sections of <paramref name="whole"/> (the machine with the case written into it) when they are the ones asked for.
    /// </summary>
    public static HardwareInfo Narrow(HardwareInfo whole, HardwareCategory category)
    {
        var narrowed = FakeHardwareData.Create(whole.CollectedAtUtc, category);
        return category switch
        {
            HardwareCategory.Board => narrowed with { Board = whole.Board },
            HardwareCategory.Memory => narrowed with { Memory = whole.Memory },
            HardwareCategory.Storage => narrowed with { Storage = whole.Storage },
            HardwareCategory.Display => narrowed with { Displays = whole.Displays },
            _ => narrowed,
        };
    }

    /// <summary>The category the field is in (what get_hardware is asked for to read the field).</summary>
    public static HardwareCategory CategoryOf(RedactionCase c) => c.Field == MemoryPart ? HardwareCategory.Memory : HardwareCategory.Board;

    /// <summary>How many times <paramref name="probe"/> is in <paramref name="text"/> (any case): a verdict is the change from the same machine with a neutral value in the field.</summary>
    public static int Count(string text, string probe)
    {
        var count = 0;
        for (var at = text.IndexOf(probe, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(probe, at + probe.Length, StringComparison.OrdinalIgnoreCase))
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// The verdict of one output. <paramref name="plain"/> and <paramref name="hidden"/> are the output of the machine with the case in the
    /// field, unredacted and redacted; the two neutral ones are the same machine with a neutral value in the field (they hold the places
    /// where the serial itself sits, which a key rule hides, and which are no business of the field).
    /// </summary>
    public static RedactionVerdict Verdict(string probe, string plain, string hidden, string neutralPlain, string neutralHidden)
    {
        var inField = Count(plain, probe) - Count(neutralPlain, probe);
        if (inField <= 0)
        {
            return RedactionVerdict.NotShown;
        }

        return Count(hidden, probe) - Count(neutralHidden, probe) > 0 ? RedactionVerdict.Kept : RedactionVerdict.Hidden;
    }
}

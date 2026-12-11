using System.Globalization;
using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

internal static class DefenderEvents
{
    internal const string Provider = "Microsoft-Windows-Windows Defender";
    internal const string Channel = Provider + "/Operational";
    internal const string Source = "windowsDefender";

    private static readonly string[] Paths = new[] { "Threat ID", "Severity ID", "Action ID", "Status Code", "Error Code" }
        .Select(name => $"Event/EventData/Data[@Name='{name}']").ToArray();

    public static EventSelection Selection { get; } =
        new(Channel, [[Define(1116, "defenderDetection")], [Define(1117, "defenderAction")]]);

    private static EventDefinition Define(int id, string kind) =>
        new(Channel, Provider, id, kind, Source, TimelineCategory.All, [0], Paths);

    public static DefenderEventFields Project(EventDefinition definition, byte version, EventCell[] data, string? issue)
    {
        if (!definition.Supports(version) || issue is not null)
        {
            var reason = !definition.Supports(version) ? "schemaVersion" : issue!;
            return new(Details: CrashTimelineReader.Missing<string>(Source, [reason]));
        }

        return new(Number(data[0], long.MaxValue).Map(n => (long)n),
            Number(data[1], uint.MaxValue).Map(n => (uint)n),
            Number(data[2], uint.MaxValue).Map(n => (uint)n),
            Number(data[3], uint.MaxValue).Map(n => (uint)n),
            Number(data[4], uint.MaxValue, allowHex: true).Map(n => FormattableString.Invariant($"0x{n:X8}")));
    }

    // The v0 manifest declares these fields as strings. Accept only bounded decimal digits
    // and, for the error code, the provider's eight-digit hexadecimal representation.
    private static Value<ulong> Number(EventCell cell, ulong max, bool allowHex = false)
    {
        if (cell.Text is { Length: > 0 and <= 19 } text)
        {
            var hex = allowHex && text.Length == 10 && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            var digits = hex ? text.AsSpan(2) : text.AsSpan();
            if (ulong.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var value) && digits[^1] != '\0' && value <= max)
            {
                return Value.Ok(value, Source);
            }
        }
        return cell.Missing || cell.Text == "" ? Value.NotCollected<ulong>(Source, "fieldMissing")
            : Value.Failed<ulong>(Source, "invalidField");
    }
}

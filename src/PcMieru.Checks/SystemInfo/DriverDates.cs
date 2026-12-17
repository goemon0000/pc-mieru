using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

public sealed record DriverDateFields(Value<string> DriverDate, Value<int> AgeDays, Value<string> DriverVersion,
    Value<string> DriverProvider, Value<string> InfName, Value<string> DeviceClass);
public sealed record DriverDateEntry(string Ref, string Kind, DriverDateFields Fields);

internal sealed class DriverDateScan(DateOnly takenOn, int minAgeDays)
{
    internal const string Source = "wmi:Win32_PnPSignedDriver";
    internal const string Select = "SELECT DriverDate, DriverVersion, DriverProviderName, InfName, DeviceClass FROM Win32_PnPSignedDriver";

    private static readonly HashSet<string> PublicClasses = new(StringComparer.Ordinal)
    {
        "AUDIOENDPOINT", "BLUETOOTH", "DISKDRIVE", "DISPLAY", "FIRMWARE", "HIDCLASS", "KEYBOARD",
        "MEDIA", "MONITOR", "MOUSE", "NET", "PRINTER", "PROCESSOR", "SCSIADAPTER", "SOFTWARECOMPONENT", "SYSTEM", "USB",
    };

    private readonly object _gate = new();
    private readonly List<Row> _rows = [];
    private int _scanned;
    private bool _sealed;

    public bool Add(IWmiRow row, LaneJob job, QueryDeadline deadline, CancellationToken ct)
    {
        var rawDate = row["DriverDate"];
        var date = ParseDate(rawDate);
        var projected = date is null || date > takenOn || takenOn.DayNumber - date.Value.DayNumber >= minAgeDays
            ? Project(row, rawDate, date) : null;
        lock (_gate)
        {
            if (_sealed || job.IsAbandoned || deadline.IsExpired || ct.IsCancellationRequested)
            {
                return false;
            }
            if (projected is not null)
            {
                _rows.Add(projected);
            }
            return ++_scanned < FailuresReader.DriverScanLimit;
        }
    }

    private static DateOnly? ParseDate(object? raw)
    {
        // PnP also reports the INF calendar date with zero time and unspecified fractions and offset.
        if (raw is string { Length: 25 } date && date.AsSpan(8).SequenceEqual("000000.******+***"))
        {
            return DateOnly.TryParseExact(date.AsSpan(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day) ? day : null;
        }
        return WmiUtc.Parse(raw) is { } utc ? DateOnly.FromDateTime(utc) : null;
    }

    public (DriverDateEntry[] Entries, int Count) Seal(int limit, EventAliases aliases)
    {
        lock (_gate)
        {
            _sealed = true;
        }
        // No provider name or device identifier is retained. Order tied dates before assigning response-local references.
        var entries = _rows.OrderBy(row => row.Day ?? int.MaxValue)
            .ThenBy(row => row.Fields.InfName.Data, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DriverVersion.Data, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DriverProvider.Data, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DeviceClass.Data, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DriverDate.Detail, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.InfName.Detail, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DriverVersion.Detail, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DriverProvider.Detail, StringComparer.Ordinal)
            .ThenBy(row => row.Fields.DeviceClass.Detail, StringComparer.Ordinal)
            .Take(limit)
            .Select((row, i) => new DriverDateEntry(FormattableString.Invariant($"d{i + 1}"), "driverDate", row.Fields with
            {
                DriverProvider = row.Fields.DriverProvider.Map(key => aliases.Name(Source, Source, "driver-provider", key)),
                DeviceClass = row.Fields.DeviceClass.Map(key => PublicClasses.Contains(key)
                    ? key : aliases.Name(Source, Source, "device-class", key)),
            })).ToArray();
        return (entries, _rows.Count);
    }

    private Row Project(IWmiRow row, object? rawDate, DateOnly? date)
    {
        var validDate = date is { } value && value <= takenOn ? date : null;
        var dateIssue = rawDate is null or "" ? "fieldMissing" : "invalidField";
        var version = row["DriverVersion"];
        var inf = row["InfName"];
        var provider = Identity(row["DriverProviderName"]);
        var deviceClass = row["DeviceClass"];
        var className = deviceClass is string { Length: <= 32 } name ? name.ToUpperInvariant() : null;
        var classKey = className is not null && PublicClasses.Contains(className) ? Value.Ok(className, Source) : Identity(deviceClass);
        return new(validDate?.DayNumber, new(
            validDate is { } day ? Value.Ok(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Source)
                : Missing<string>(dateIssue),
            validDate is { } ageDay ? Value.Ok(takenOn.DayNumber - ageDay.DayNumber, Source) : Missing<int>(dateIssue),
            version is string ver && DiagnosticEventFields.DriverVersion().IsMatch(ver) ? Value.Ok(ver, Source)
                : Missing<string>(FieldIssue(version)),
            provider,
            inf is string file && DiagnosticEventFields.InfName().IsMatch(file) && file.All(char.IsAscii)
                ? Value.Ok(file.ToLowerInvariant(), Source)
                : Missing<string>(FieldIssue(inf)),
            classKey));
    }

    private static Value<string> Identity(object? raw) => raw is string { Length: > 0 and <= 96 } name && !string.IsNullOrWhiteSpace(name)
        ? Value.Ok(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(name.ToUpperInvariant().AsSpan()))), Source)
        : Missing<string>(FieldIssue(raw));

    private static string FieldIssue(object? raw) => raw is null or "" ? "fieldMissing" : "invalidField";
    internal static Value<T> Missing<T>(string issue) => Value.Missing<T>(DiagnosticEventReader.Status(issue), Source, issue);

    private sealed record Row(int? Day, DriverDateFields Fields);
}

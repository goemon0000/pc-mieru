using System.Globalization;
using PcMieru.Core.Resale;

namespace PcMieru.Core.Karte;

/// <summary>One row of the monthly table as text, in the order of <see cref="KarteText.Headers"/>.</summary>
public sealed record KarteCells(string Month, string Part, string Grown, string Total, string Hours, string Used, string Spare,
    string Warning, string Temperature, string Fan)
{
    public string[] ToArray() => [Month, Part, Grown, Total, Hours, Used, Spare, Warning, Temperature, Fan];
}

/// <summary>The words of the monthly table, shared by the tab and the command so that both say the same thing.</summary>
public static class KarteText
{
    /// <summary>A column that does not exist for this kind of part (a drive has no fan). It is not a reading that failed.</summary>
    public const string NotApplicable = "–";

    // "pcmi karte" shows the table without creating the services, which is where the other words of a report are registered.
    static KarteText()
    {
        ResaleStrings.Register();
        KarteStrings.Register();
    }

    public static IReadOnlyList<string> Headers(Language language) =>
        [.. new[] { "month", "part", "grown", "total", "hours", "used", "spare", "warning", "temperature", "fan" }
            .Select(name => Get("col." + name, language))];

    public static string Part(KarteLine line, Language language)
    {
        var name = line.Name ?? Get("nameless", language);
        return (line.IsGpu ? "GPU: " : "") + (line.Ordinal > 0 ? name + " #" + N(line.Ordinal) : name);
    }

    public static KarteCells Cells(KarteLine line, KarteRow row, Language language)
    {
        var month = row.From == row.To ? row.From.ToString() : row.From + " – " + row.To;
        var part = Part(line, language);
        if (row.Kind != KarteRowKind.Values)
        {
            return new(month, part, Get("row." + row.Kind.ToString().ToLowerInvariant(), language), "", "", "", "", "", "", "");
        }

        if (row.Gpu is { } gpu)
        {
            return new(month, part, NotApplicable, NotApplicable, NotApplicable, NotApplicable, NotApplicable, NotApplicable,
                Reading<double>(gpu.Celsius, Celsius, language), Fan(gpu, language));
        }

        var health = row.Drive!.Health.Data;
        return new(month, part, Grown(row, language),
            Reading(health?.DataWrittenBytes, ConditionRenderer.CounterBytes, language),
            Reading(health?.PowerOnHours, v => v.ToString(), language),
            Reading(health?.PercentageUsed, Percent, language),
            Reading(health?.AvailableSparePercent, Percent, language),
            health is null ? Missing(language) : Warning(health, language),
            Reading(health?.TemperatureC, Celsius, language), NotApplicable);
    }

    /// <summary>One sentence per line that starts because a counter went down: what fell, and that the reason is not known.</summary>
    public static IReadOnlyList<string> Drops(KarteTable table, Language language) =>
        [.. table.Lines.Where(l => l.Drops.Count > 0).Select(line => F("drop", language, ("part", Part(line, language)),
            ("month", line.Rows[0].From.ToString()), ("items", string.Join("; ", line.Drops.Select(d => Drop(d, language))))))];

    /// <summary>What has to be said about the table as a whole: what cannot be shown yet, what was left out, and what is an estimate.</summary>
    public static IReadOnlyList<string> Notes(KarteTable table, Language language)
    {
        var notes = new List<string>();
        if (table.Records == 0)
        {
            notes.Add(Get("empty", language));
        }
        else if (table.Records == 1)
        {
            notes.Add(Get("one", language));
        }
        else if (table.Months == 1)
        {
            notes.Add(Get("oneMonth", language));
        }

        if (table.ClockUntrusted > 0)
        {
            notes.Add(F("clock", language, ("count", N(table.ClockUntrusted))));
        }

        if (table.Lines.Any(l => l.Estimated))
        {
            notes.Add(Get("estimate", language));
        }

        if (table.Records > 0)
        {
            notes.Add(Get("moment", language));
        }

        return notes;
    }

    /// <summary>CPU and case fans are not read. This is always said, also before the first record.</summary>
    public static string FansNotRead(Language language) => Get("fans", language);

    /// <summary>A file of the folder that is not in the table, by the warning codes of the check history.</summary>
    public static string Warning(string code, int count, Language language) => F("warn." + code, language, ("count", N(count)));

    /// <summary>Records beyond the number that is read at once.</summary>
    public static string NotRead(int count, Language language) => F("warn.older", language, ("count", N(count)));

    public static string Saved(KarteDocument record, Language language) => F("saved", language, ("time", Time(record)));

    /// <param name="code">A failure code of the store, or "measure".</param>
    public static string NotSaved(string? code, Language language) => F("notsaved", language, ("reason",
        Get("fail." + (code is "access_denied" or "disk_full" or "io_error" or "measure" ? code : "other"), language)));

    public static string FolderFailed(Language language) => Get("folder", language);
    public static string SampleRefused(Language language) => Get("sample", language);

    /// <summary>The time of a record by the clock of this PC, in one form everywhere.</summary>
    public static string Time(KarteDocument record) =>
        record.MeasuredAt().ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Grown(KarteRow row, Language language)
    {
        if (row.First)
        {
            return Get("first", language);
        }

        if (row.WrittenSince is not { } bytes)
        {
            return Missing(language);
        }

        var text = "+" + ConditionRenderer.CounterBytes(new(bytes));
        return row.Since is { } since
            ? F("since", language, ("value", text), ("date", since.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))) : text;
    }

    // NVMe drives report a code; a SATA drive reports passed or failed, which Windows does not hand on.
    private static string Warning(ConditionHealth health, Language language) => health switch
    {
        { Kind: "nvme", CriticalWarning: { IsOk: true, Data: 0 } } or { Kind: "ata", SmartPassed: { IsOk: true, Data: true } } =>
            Strings.Get("report.resale.none", language),
        { Kind: "nvme", CriticalWarning.IsOk: true } => Strings.Format("report.resale.warningCode",
            new Dictionary<string, string> { ["code"] = N(health.CriticalWarning.Data) }, language),
        { Kind: "ata", SmartPassed.IsOk: true } => Get("warned", language),
        _ => Missing(language)
    };

    private static string Fan(KarteGpu gpu, Language language)
    {
        var parts = new List<string>();
        if (gpu.FanPercent.IsOk)
        {
            parts.Add(Percent(gpu.FanPercent.Data));
        }

        if (gpu.FanRpm.IsOk)
        {
            parts.Add(N(gpu.FanRpm.Data) + " rpm");
        }

        return parts.Count > 0 ? string.Join(" / ", parts) : Missing(language);
    }

    private static string Drop(KarteDrop drop, Language language)
    {
        var (from, to) = (drop.From.ToString(CultureInfo.InvariantCulture), drop.To.ToString(CultureInfo.InvariantCulture));
        if (drop.Counter == KarteCounter.DataWritten)
        {
            var (a, b) = (ConditionRenderer.CounterBytes(new(drop.From)), ConditionRenderer.CounterBytes(new(drop.To)));
            (from, to) = a == b ? (from + " B", to + " B") : (a, b);
        }

        return F("drop.item", language, ("counter", Get("counter." + drop.Counter.ToString().ToLowerInvariant(), language)),
            ("from", from), ("to", to));
    }

    private static string Reading<T>(ConditionValue<T>? value, Func<T, string> text, Language language) =>
        value is { IsOk: true } read ? text(read.Data!) : Missing(language);

    private static string Missing(Language language) => Strings.Get("report.resale.missing", language);
    private static string Celsius(double value) => ConditionRenderer.Num(value) + " °C";
    private static string Percent(double value) => ConditionRenderer.Num(value) + "%";
    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Get(string key, Language language) => Strings.Get("report.karte." + key, language);

    private static string F(string key, Language language, params (string Key, string Value)[] args) =>
        Strings.Format("report.karte." + key, args.ToDictionary(a => a.Key, a => a.Value), language);
}

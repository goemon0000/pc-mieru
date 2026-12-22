using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcMieru.Core.Resale;

public sealed record ResaleText(string Text, bool Truncated, IReadOnlyList<string> UnfilledNotes, bool NotesMayIdentifyPerson)
{
    public IReadOnlyList<string> NotMeasured { get; init; } = [];
}

/// <summary>Plain-text rendering of the allow-listed measurements and the seller's separate notes.</summary>
public sealed partial class ConditionRenderer
{
    private readonly Language _language;
    private readonly TimeZoneInfo _timeZone;
    private readonly List<(string Section, string Label)> _missing = [];
    private readonly HashSet<string> _missingSections = [];
    private readonly List<string> _warnings = [];
    private readonly HashSet<string> _warningKinds = [];
    private readonly List<string> _unfilled = [];
    private readonly List<List<string>> _groups = [];
    private string _section = "";
    private string _summarySection = "";

    private ConditionRenderer(Language language, TimeZoneInfo timeZone)
    {
        _language = language;
        _timeZone = timeZone;
        ResaleStrings.Register();
    }

    /// <param name="historyUnread">Some check records of this PC exist that could not be read: the text must not say that there are none.</param>
    public static ResaleText Render(ConditionDocument document, ListingDocument? notes, Language language,
        bool shortText = false, TimeZoneInfo? timeZone = null, bool historyUnread = false) =>
        new ConditionRenderer(language, timeZone ?? TimeZoneInfo.Local).RenderDocument(document, notes, shortText, historyUnread);

    private string Label(string key) => Strings.Get("report.resale." + key, _language);
    private string F(string key, params (string Name, string Value)[] values) =>
        Strings.Format("report.resale." + key, values.ToDictionary(v => v.Name, v => v.Value), _language);
    private static string N<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.InvariantCulture);
    internal static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Bytes(long value) => value >= 1_000_000_000_000L
        ? Num(value / 1_000_000_000_000d) + " TB" : Num(value / 1_000_000_000d) + " GB";
    private static string MemoryBytes(long value) => Num(value / 1073741824d) + " GB";
    internal static string CounterBytes(U128 value) => value.Value < (UInt128)long.MaxValue
        ? Bytes((long)value.Value) : value + " B";
    private string Date(string value, bool trusted = true)
    {
        var date = DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
        return (trusted ? TimeZoneInfo.ConvertTime(date, _timeZone) : date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string MeasurementDate(ConditionDocument document, Language language, TimeZoneInfo? timeZone = null)
    {
        var renderer = new ConditionRenderer(language, timeZone ?? TimeZoneInfo.Local);
        return renderer.Date(document.MeasuredAtUtc, document.ClockTrusted) +
            (document.ClockTrusted ? "" : " (" + renderer.Label("clockUntrusted") + ")");
    }

    private string MeasuredLine(ConditionDocument d) => F("measured", ("date", Date(d.MeasuredAtUtc, d.ClockTrusted)), ("app", d.Producer.App),
        ("version", d.Producer.Version), ("environment", Label("enum." + d.Producer.Environment))) +
        (d.ClockTrusted ? "" : " (" + Label("clockUntrusted") + ")");

    private string Value<T>(ConditionValue<T> value, string label, Func<T, string>? format = null)
    {
        if (value.IsOk && value.Data is { } data)
        {
            return format is null ? data.ToString()! : format(data);
        }

        Missing(label);
        return Label("missing");
    }

    private void Missing(string label)
    {
        _missing.Add((_section, label));
        _missingSections.Add(_summarySection);
    }

    private string Field<T>(string key, ConditionValue<T> value, Func<T, string>? format = null)
    {
        var label = Label(key);
        return label + ": " + Value(value, label, format);
    }

    /// <summary>A reading this kind of drive does not have is left out, not reported as "not measured". One that was read anyway is shown.</summary>
    private void AddReading<T>(List<string> parts, bool applies, string key, ConditionValue<T> value, Func<T, string> format)
    {
        if (applies || value.IsOk)
        {
            parts.Add(Field(key, value, format));
        }
    }

    /// <summary>One line per part, so the list stays short enough to read.</summary>
    private IEnumerable<string> MissingLines() => _missing.Distinct().GroupBy(m => m.Section).Select(group =>
    {
        var labels = group.Select(m => m.Label).Where(label => label != group.Key).ToArray();
        return labels.Length == 0 ? group.Key : group.Key + ": " + string.Join(" / ", labels);
    });

    private string EnumLabel(string value) => Label("enum." + value);
    private string YesNo(bool value) => Label(value ? "enum.yes" : "enum.no");
    private string OnOff(bool value) => Label(value ? "enum.enabled" : "enum.disabled");
    private string GroupLine(params string[] parts) => string.Join(" / ", parts);
    private void Section(string key) => _section = _summarySection = Label(key);
    private List<string> Group(string heading)
    {
        var group = new List<string> { "【" + Label(heading) + "】" }; // i18n-ok: symbol
        _groups.Add(group);
        return group;
    }

    private void List<T>(ConditionValue<T[]> value, string key, List<string> target, Action<T, int> write)
    {
        Section(key);
        if (!value.IsOk || value.Data is null)
        {
            target.Add(Label(key) + ": " + Value(value, Label(key)));
        }
        else if (value.Data.Length == 0)
        {
            target.Add(Label(key) + ": " + Label("none"));
        }
        else
        {
            for (var i = 0; i < value.Data.Length; i++)
            {
                write(value.Data[i], i);
            }
        }
    }

    private ResaleText RenderDocument(ConditionDocument d, ListingDocument? listing, bool shortText, bool historyUnread)
    {
        var main = Group("configuration");
        Section("cpu");
        main.Add(GroupLine(Field("cpu", d.Cpu.Name), F("cores", ("cores", Value(d.Cpu.Cores, Label("coreCount"), N)),
            ("threads", Value(d.Cpu.Threads, Label("threadCount"), N))), Field("maxClock", d.Cpu.MaxClockMhz, x => N(x) + " MHz")));
        Section("memory");
        main.Add(GroupLine(Field("memory", d.Memory.TotalBytes, MemoryBytes), Field("slots", d.Memory.SlotsTotal, N)));
        var moduleDetails = new List<string>();
        List(d.Memory.Modules, "modules", moduleDetails, (m, i) =>
        {
            var row = GroupLine(Field("slot", m.Slot), Field("capacity", m.CapacityBytes, MemoryBytes), Field("type", m.Type, EnumLabel),
                Field("speed", m.SpeedMtPerSec, x => N(x) + " MT/s"), Field("manufacturer", m.Manufacturer), Field("partNumber", m.PartNumber));
            moduleDetails.Add("  " + row);
        });
        if (d.Memory.Modules.IsOk && d.Memory.Modules.Data is { } modules)
        {
            main.Add(Label("modules") + ": " + N(modules.Length));
        }
        else
        {
            main.AddRange(moduleDetails);
            moduleDetails.Clear();
        }
        List(d.Gpus, "gpu", main, (g, i) => main.Add(GroupLine(Field("gpu", g.Name), Field("vendor", g.Vendor),
            Field("pciId", g.PciId), Field("vram", g.DedicatedBytes, Bytes))));
        List(d.Storage, "storage", main, (s, i) => main.Add(GroupLine(
            Label("storage") + " " + N(i + 1) + ": " + Value(s.Model, Label("model")), Field("capacity", s.CapacityBytes, Bytes),
            Field("bus", s.Bus, EnumLabel), Field("media", s.MediaType, EnumLabel))));

        var health = Group("health");
        List(d.Storage, "health", health, (s, i) => RenderHealth(s, i + 1, health));
        var battery = Group("battery");
        Section("battery");
        if (!d.Battery.IsOk || d.Battery.Data is null)
        {
            battery.Add(Value(d.Battery, Label("battery")));
        }
        else
        {
            var b = d.Battery.Data;
            battery.Add(Field("present", b.Present, YesNo));
            var applies = b.Present is not { IsOk: true, Data: false };
            var parts = new List<string>();
            AddReading(parts, applies, "design", b.DesignMwh, x => Num(x / 1000d) + " Wh");
            AddReading(parts, applies, "full", b.FullMwh, x => Num(x / 1000d) + " Wh");
            var ratio = b.DesignMwh.IsOk && b.FullMwh.IsOk && b.DesignMwh.Data > 0
                ? new ConditionValue<double>(ValueStatus.Ok, (double)b.FullMwh.Data / b.DesignMwh.Data * 100, "none") : default;
            AddReading(parts, applies, "chargeRatio", ratio, x => Num(x) + "%");

            AddReading(parts, applies, "cycles", b.CycleCount, N);
            AddReading(parts, applies, "chemistry", b.Chemistry, x => x);
            if (parts.Count > 0)
            {
                battery.Add(GroupLine([.. parts]));
            }
        }

        var seller = Group("seller");
        RenderListing(listing ?? new(), seller);
        var checks = Group("checks");
        if (historyUnread)
        {
            Section("checks");
            Missing(Label("checks"));
            checks.Add(Label("historyUnread"));
        }
        else if (d.Checks.Length == 0)
        {
            checks.Add(Label("noHistory"));
        }

        foreach (var check in d.Checks)
        {
            var result = GroupLine(EnumLabel(check.Kind), F("minutes", ("minutes", Num(check.DurationSec / 60))),
                EnumLabel(check.Outcome), EnumLabel(check.Verdict), Date(check.FinishedAtUtc), check.AppVersion);
            checks.Add(result);
            if (check.Outcome != "completed" || check.Verdict is "caution" or "check")
            {
                Warn("checkWarning", EnumLabel(check.Kind) + " " + Date(check.FinishedAtUtc));
            }
        }

        var system = Group("system");
        system.AddRange(moduleDetails);
        Section("system");
        system.Add(GroupLine(Field("manufacturer", d.System.Manufacturer), Field("model", d.System.Product),
            Field("chassis", d.System.Chassis, EnumLabel)));
        system.Add(GroupLine(Field("boardManufacturer", d.System.BoardManufacturer), Field("boardModel", d.System.BoardProduct)));
        system.Add(GroupLine(Field("bios", d.System.BiosVersion), Field("biosDate", d.System.BiosDate),
            Field("secureBoot", d.System.SecureBoot, OnOff), Field("tpm", d.System.TpmVersion)));
        Section("os");
        system.Add(GroupLine(Field("os", d.Os.Name), Field("edition", d.Os.Edition), Field("version", d.Os.DisplayVersion)));
        Section("storage");
        if (d.Storage.IsOk && d.Storage.Data is { } disks)
        {
            for (var i = 0; i < disks.Length; i++)
            {
                system.Add(Label("storage") + " " + N(i + 1) + " / " + Field("firmware", disks[i].Firmware));
            }
        }

        List(d.Thermal, "thermal", system, (t, i) => system.Add(GroupLine(EnumLabel(t.Part) + " " + N(t.Index + 1),
            Field("temperature", t.Celsius, x => Num(x) + " °C"))));
        var peripheral = Group("peripheral");
        List(d.Displays, "display", peripheral, (v, i) => peripheral.Add(GroupLine(Label("display") + " " + N(i + 1),
            v.HeightPx.IsOk ? Field("resolution", v.WidthPx, x => N(x) + "×" + N(v.HeightPx.Data)) : Field("resolution", v.HeightPx, N),
            Field("diagonal", v.DiagonalInches, Num), Field("type", v.Internal, x => EnumLabel(x ? "builtin" : "external")))));
        List(d.Network, "network", peripheral, (a, i) =>
        {
            var parts = new List<string> { Label("network") + " " + N(i + 1), Field("type", a.Kind, EnumLabel) };
            var wired = a.Kind is { IsOk: true, Data: not "wifi" };
            // The speed of a cable that is not plugged in says nothing about the PC.
            AddReading(parts, false, "linkSpeed", a.LinkSpeedBitsPerSec, x => Num(x / 1_000_000d) + " Mbps");
            AddReading(parts, !wired, "wifiStandard", a.WifiStandard, x => x);
            peripheral.Add(GroupLine([.. parts]));
        });

        var footer = new List<string>();
        if (_warnings.Count > 0)
        {
            var warningDetails = string.Join(" / ", _warnings);
            footer.Add(Label("caution") + ": " + (shortText && warningDetails.Length > 300
                ? string.Join(" / ", _warningKinds) : warningDetails));
        }

        footer.Add("【" + Label("notMeasured") + "】"); // i18n-ok: symbol
        var missingLine = footer.Count;
        footer.Add(_missing.Count == 0 ? Label("none") :
            shortText ? string.Join(", ", _missingSections) : string.Join('\n', MissingLines()));
        footer.Add(MeasuredLine(d));
        footer.Add(Label("disclaimer"));

        // The first line, outside the lines the short text may drop: a sample must never pass for a measurement.
        string[] head = IsSample(d) ? [Label("sample")] : [];
        string Join(List<string> body) => string.Join('\n', head.Concat(body).Concat(footer));

        // Keep the body in priority order and remove complete lines from the end.
        var lines = _groups.Where(g => g.Count > 1).SelectMany(g => g).ToList();
        var truncated = false;
        if (shortText)
        {
            // Even the mandatory summary must fit for a maximum-sized input.
            if (Join([]).Length > 1000)
            {
                footer[missingLine] = N(_missing.Count);
                truncated = true;
            }

            if (Join([]).Length > 1000 && _warnings.Count > 0)
            {
                footer[0] = Label("caution") + ": " + N(_warnings.Count);
                truncated = true;
            }

            while (Join(lines).Length > 1000 && lines.Count > 0)
            {
                lines.RemoveAt(lines.Count - 1);
                if (lines.Count > 0 && lines[^1].StartsWith('【'))
                {
                    lines.RemoveAt(lines.Count - 1);
                }

                truncated = true;
            }
        }

        return new(Join(lines), truncated, _unfilled, listing is not null && IdentifyingNotes(listing))
        {
            NotMeasured = MissingLines().ToArray()
        };
    }

    /// <summary>True when any value comes from the built-in sample hardware (source "fake" or "fake-…").</summary>
    private static bool IsSample(ConditionDocument document) =>
        HasSampleSource(JsonSerializer.SerializeToElement(document, ConditionJsonContext.Default.ConditionDocument));

    private static bool HasSampleSource(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(p =>
            p.NameEquals("source") && p.Value.ValueKind == JsonValueKind.String
                ? p.Value.GetString()!.StartsWith("fake", StringComparison.Ordinal)
                : HasSampleSource(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasSampleSource),
        _ => false,
    };

    private void RenderHealth(ConditionStorage drive, int number, List<string> lines)
    {
        var label = Label("storage") + " " + N(number);
        Section("health");
        _section = label;
        if (!drive.Health.IsOk || drive.Health.Data is not { } h)
        {
            lines.Add(label + ": " + Value(drive.Health, Label("health")));
            _missingSections.Add(label + " / " + Label("health"));
            return;
        }

        var nvme = h.Kind == "nvme";
        var general = new List<string> { label + " (" + EnumLabel(h.Kind) + ")" };
        // ATA attribute 9 has no fixed unit (docs: hours on most, minutes or half minutes on some), so the reading is shown as what the drive says.
        AddReading(general, true, nvme ? "hours" : "hoursReported", h.PowerOnHours, x => x.ToString());
        AddReading(general, true, "powerCycles", h.PowerCycles, x => x.ToString());
        AddReading(general, true, "written", h.DataWrittenBytes, CounterBytes);
        AddReading(general, true, "read", h.DataReadBytes, CounterBytes);
        AddReading(general, true, "temperature", h.TemperatureC, x => Num(x) + " °C");
        AddReading(general, nvme, "unsafeShutdowns", h.UnsafeShutdowns, x => x.ToString());
        lines.Add(GroupLine([.. general]));

        lines.Add("  " + (nvme
            ? Field("driveWarning", h.CriticalWarning, x => x == 0 ? Label("none") : F("warningCode", ("code", N(x))))
            : Field("driveWarning", h.SmartPassed, x => Label(x ? "none" : "enum.yes"))));

        var specific = new List<string>();
        AddReading(specific, nvme, "wear", h.PercentageUsed, x => Num(x) + "%");
        AddReading(specific, nvme, "spare", h.AvailableSparePercent, x => Num(x) + "%");
        AddReading(specific, nvme, "threshold", h.AvailableSpareThresholdPercent, x => Num(x) + "%");
        AddReading(specific, nvme, "mediaErrors", h.MediaErrors, x => x.ToString());
        AddReading(specific, !nvme, "reallocated", h.ReallocatedSectors, x => x.ToString());
        AddReading(specific, !nvme, "pending", h.PendingSectors, x => x.ToString());
        AddReading(specific, !nvme, "uncorrectable", h.OfflineUncorrectable, x => x.ToString());
        AddReading(specific, !nvme, "crcErrors", h.CrcErrors, x => x.ToString());
        lines.Add("  " + GroupLine([.. specific]));

        // A value that is shown is also judged, whatever kind of drive reported it.
        if (h.CriticalWarning.IsOk && h.CriticalWarning.Data != 0) Warn("reportedWarning", label, N(h.CriticalWarning.Data));
        if (h.SmartPassed.IsOk && !h.SmartPassed.Data) Warn("reportedWarning", label);
        if (h.PercentageUsed.IsOk && h.PercentageUsed.Data >= 100) Warn("wearWarning", label, Num(h.PercentageUsed.Data) + "%");
        if (h.AvailableSparePercent.IsOk && h.AvailableSpareThresholdPercent.IsOk &&
            h.AvailableSparePercent.Data < h.AvailableSpareThresholdPercent.Data) Warn("spareWarning", label);
        if (Positive(h.MediaErrors)) Warn("mediaErrors", label, h.MediaErrors.Data.ToString());
        if (Positive(h.ReallocatedSectors)) Warn("reallocated", label, h.ReallocatedSectors.Data.ToString());
        if (Positive(h.PendingSectors)) Warn("pending", label, h.PendingSectors.Data.ToString());
        if (Positive(h.OfflineUncorrectable)) Warn("uncorrectable", label, h.OfflineUncorrectable.Data.ToString());
    }

    private static bool Positive(ConditionValue<U128> value) => value.IsOk && value.Data.Value > 0;

    private void Warn(string key, string label, string? reading = null)
    {
        _warnings.Add(label + ": " + Label(key) + (reading is null ? "" : " (" + reading + ")"));
        _warningKinds.Add(Label(key));
    }

    private void RenderListing(ListingDocument notes, List<string> lines)
    {
        void Note(string key, string? value, bool enumeration = false)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                _unfilled.Add(Label(key));
            }
            else
            {
                lines.Add(Label(key) + ": " + (enumeration ? EnumLabel(value) : value));
            }
        }

        Note("purchasedAt", notes.PurchasedAt);
        Note("purchasedAs", notes.PurchasedAs, true);
        Note("warranty", notes.WarrantyUntil);
        Note("usage", notes.Usage);
        Note("smoking", notes.Smoking, true);
        Note("pets", notes.Pets, true);
        Note("cosmetic", notes.Cosmetic);
        Note("defects", notes.Defects);
        Note("repairs", notes.Repairs);
        Note("accessories", notes.Accessories);
        Note("osIncluded", notes.OsIncluded);
        Note("wiped", notes.Wiped, true);
        Note("wipeMethod", notes.WipeMethod);
    }

    private static bool IdentifyingNotes(ListingDocument notes) =>
        new[] { notes.Usage, notes.Cosmetic, notes.Defects, notes.Repairs, notes.Accessories, notes.OsIncluded, notes.WipeMethod }
            .Any(text => text is not null && MayIdentifyPerson(text));

    public static bool MayIdentifyPerson(string text) => ContactPattern().IsMatch(text) ||
        text.Split(' ', ',', ';', '\n').Any(Reporting.SerialMatcher.LooksLikeSerial);

    [GeneratedRegex(@"\b[^\s@]+@[^\s@]+\.[^\s@]+\b|(?:\+?\d[\d(). -]{6,}\d)")]
    private static partial Regex ContactPattern();
}

using System.Globalization;
using PcMieru.Core;
using PcMieru.Core.Karte;
using PcMieru.Core.Resale;

namespace PcMieru.TestSupport;

/// <summary>Made-up records of the monthly log (docs/SPEC-RESALE.md section 9). Nothing here was read from a PC.</summary>
internal static class KarteSamples
{
    public static KarteDocument Record(DateTimeOffset time, params ConditionStorage[] drives) => Record(time, drives, []);

    public static KarteDocument Record(DateTimeOffset time, ConditionStorage[] drives, KarteGpu[] gpus, bool trusted = true) =>
        new(KarteDocument.FormatId, Guid.NewGuid().ToString("N"),
            new ConditionDocument(ConditionDocument.FormatId, new("PCMieru", "0.0.0", "windows"),
                time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), trusted,
                new(None<string>(), None<string>(), None<string>(), None<string>(), None<string>(), None<string>(), None<string>(), None<bool>(), None<string>()),
                new(None<string>(), None<int>(), None<int>(), None<int>()), new(None<long>(), None<int>(), None<ConditionMemoryModule[]>()),
                None<ConditionGpu[]>(), Ok(drives), None<ConditionBattery>(), None<ConditionDisplay[]>(), None<ConditionNetwork[]>(),
                None<ConditionThermal[]>(), new(None<string>(), None<string>(), None<string>()), []),
            Ok(gpus));

    /// <summary>A drive with its three growing counters; a null one was not measured.</summary>
    public static ConditionStorage Drive(string model, long? hours, long? gigabytes = 100, long? cycles = 10, int warning = 0, long size = 1_000_000_000_000) =>
        new(0, Ok(model), None<string>(), Ok("nvme"), Ok("ssd"), Ok(size),
            Ok(new ConditionHealth("nvme", Ok(40.0), Count(hours), Count(cycles), None<U128>(), Count(gigabytes * 1_000_000_000), None<U128>(),
                Ok(3.0), Ok(100.0), Ok(10.0), Ok(warning), None<U128>(), None<bool>(), None<U128>(), None<U128>(), None<U128>(), None<U128>())));

    /// <summary>A drive in the list whose health was not read.</summary>
    public static ConditionStorage Unread(string model) => Drive(model, 0) with { Health = None<ConditionHealth>() };

    public static KarteGpu Gpu(string name, double celsius = 50, double? percent = 30, int? rpm = 1200) =>
        new(0, Ok(name), Ok(celsius), percent is { } p ? Ok(p) : None<double>(), rpm is { } r ? Ok(r) : None<int>());

    public static ConditionValue<T> Ok<T>(T value) => new(ValueStatus.Ok, value, "none");

    public static ConditionValue<T> None<T>() => new(ValueStatus.NotCollected, default, "none");

    private static ConditionValue<U128> Count(long? value) => value is { } v ? Ok(new U128((UInt128)v)) : None<U128>();
}

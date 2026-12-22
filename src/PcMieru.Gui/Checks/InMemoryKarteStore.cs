using PcMieru.Checks;
using PcMieru.Core.Karte;
using PcMieru.Core.Resale;
using PcMieru.Wire;

namespace PcMieru.Gui;

/// <summary>The records of <c>--fakes</c>, kept in memory: made-up values of a PC that does not exist. Nothing on disk is read, written or deleted.</summary>
internal sealed class InMemoryKarteStore(IEnumerable<KarteDocument>? seed = null) : IKarteStore, IFakeImplementation
{
    private readonly object _gate = new();
    private readonly List<KarteDocument> _records = [.. seed ?? []];

    /// <summary>Five records of a made-up PC: a month without a record (2026-08), and two drives of one model.</summary>
    public static IReadOnlyList<KarteDocument> Sample { get; } =
    [
        Record(1, new(2026, 6, 28, 3, 0, 0, TimeSpan.Zero), 41_200, 5_120, 3, 44, 31),
        Record(2, new(2026, 7, 30, 3, 0, 0, TimeSpan.Zero), 42_050, 5_310, 3, 47, 34),
        Record(3, new(2026, 9, 29, 3, 0, 0, TimeSpan.Zero), 43_900, 5_702, 4, 45, 30),
        Record(4, new(2026, 10, 12, 3, 0, 0, TimeSpan.Zero), 44_100, 5_760, 4, 43, 0),
        Record(5, new(2026, 10, 31, 3, 0, 0, TimeSpan.Zero), 44_720, 5_885, 4, 42, 0),
    ];

    public Task<KarteListing> ListAsync(bool moveCorruptAside, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(new KarteListing([.. _records.OrderByDescending(r => r.MeasuredAt())], [], 0, [.. _records.Select(r => r.Id)]));
        }
    }

    public Task<CheckSaveState> SaveAsync(KarteDocument record)
    {
        lock (_gate)
        {
            _records.Add(record);
        }

        return Task.FromResult(CheckSaveState.Saved(record.Id));
    }

    public Task<KarteDeletion> DeleteAsync(KarteDocument record)
    {
        lock (_gate)
        {
            return Task.FromResult(new KarteDeletion(_records.RemoveAll(r => r.Id == record.Id), 0));
        }
    }

    public Task<KarteDeletion> DeleteAllAsync(KarteListing confirmed)
    {
        lock (_gate)
        {
            return Task.FromResult(new KarteDeletion(_records.RemoveAll(r => confirmed.FileNames.Contains(r.Id)), 0));
        }
    }

    public bool HasRecordOn(DateOnly day)
    {
        lock (_gate)
        {
            return _records.Any(r => DateOnly.FromDateTime(r.MeasuredAt().ToLocalTime().DateTime) == day);
        }
    }

    public IDisposable? TryEnterDaily() => new Entered();

    /// <summary>One made-up record. The counters are in GB and hours; the second drive has a tenth of the first one's.</summary>
    internal static KarteDocument Record(int number, DateTimeOffset time, int gigabytes, int hours, int used, double celsius, double fan) =>
        new(KarteDocument.FormatId, number.ToString("x32", System.Globalization.CultureInfo.InvariantCulture),
            new ConditionDocument(ConditionDocument.FormatId, new("PCMieru", "0.0.0", "windows"),
                time.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture), true,
                new(None<string>(), None<string>(), None<string>(), None<string>(), None<string>(), None<string>(), None<string>(), None<bool>(), None<string>()),
                new(None<string>(), None<int>(), None<int>(), None<int>()), new(None<long>(), None<int>(), None<ConditionMemoryModule[]>()),
                None<ConditionGpu[]>(), Ok<ConditionStorage[]>([Drive(0, gigabytes, hours, used, celsius), Drive(1, gigabytes / 10, hours / 10, 0, celsius - 6)]),
                None<ConditionBattery>(), None<ConditionDisplay[]>(), None<ConditionNetwork[]>(), None<ConditionThermal[]>(),
                new(None<string>(), None<string>(), None<string>()), []),
            Ok<KarteGpu[]>([new(0, Ok("Sample GPU 12GB"), Ok(celsius + 5), Ok(fan), Ok((int)fan * 40))]));

    private static ConditionStorage Drive(int index, int gigabytes, int hours, int used, double celsius) =>
        new(index, Ok("Sample SSD 1TB"), None<string>(), Ok("nvme"), Ok("ssd"), Ok(1_000_204_886_016L),
            Ok(new ConditionHealth("nvme", Ok(celsius), Ok(new U128((UInt128)hours)), Ok(new U128((UInt128)(hours / 8))), None<U128>(),
                Ok(new U128((UInt128)gigabytes * 1_000_000_000)), None<U128>(), Ok((double)used), Ok(100.0), Ok(10.0), Ok(0), None<U128>(),
                None<bool>(), None<U128>(), None<U128>(), None<U128>(), None<U128>())));

    private static ConditionValue<T> Ok<T>(T value) => new(ValueStatus.Ok, value, "none");

    private static ConditionValue<T> None<T>() => new(ValueStatus.NotCollected, default, "none");

    private sealed class Entered : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

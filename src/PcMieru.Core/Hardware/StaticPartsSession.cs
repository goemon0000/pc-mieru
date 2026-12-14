using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Smbios;

namespace PcMieru.Core.Hardware;

/// <summary>Owned by a parts-detail consumer. Each category shares one read until invalidation or disposal of the owner.</summary>
public sealed class StaticPartsSession
{
    private sealed class Cache(Func<Value<SmbiosTable>> firmware)
    {
        internal readonly Lazy<Value<SmbiosTable>> Firmware = new(firmware);
        internal readonly Dictionary<HardwareCategory, Task<StaticPartDetails>> Reads = new();
    }

    private readonly object _gate = new();
    private readonly Func<Value<SmbiosTable>> _firmware;
    private readonly Func<HardwareCategory, Value<SmbiosTable>, StaticPartDetails> _collect;
    private Cache _cache;

    public StaticPartsSession() : this(() => SmbiosReader.ReadFirmware().Strict)
    {
    }

    internal StaticPartsSession(Func<Value<SmbiosTable>> firmware) : this(firmware, Collect)
    {
    }

    internal StaticPartsSession(Func<Value<SmbiosTable>> firmware, Func<HardwareCategory, Value<SmbiosTable>, StaticPartDetails> collect)
    {
        _firmware = firmware;
        _collect = collect;
        _cache = new Cache(firmware);
    }

    public static bool Supports(HardwareCategory category) =>
        category is HardwareCategory.Cpu or HardwareCategory.Memory or HardwareCategory.Board;

    public Task<StaticPartDetails> GetAsync(HardwareCategory category, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(Supports(category), false, nameof(category));
        ct.ThrowIfCancellationRequested();
        Task<StaticPartDetails> read;
        lock (_gate)
        {
            var cache = _cache;
            if (!cache.Reads.TryGetValue(category, out read!))
            {
                cache.Reads[category] = read = Task.Run(() => _collect(category, cache.Firmware.Value));
            }
        }

        return read.WaitAsync(ct);
    }

    /// <summary>
    /// The firmware snapshot the pages of this session are made from. Every static category reads it, so after a page it is already there and
    /// this costs nothing; asked first, it starts the same read the page would have started.
    /// </summary>
    internal Task<Value<SmbiosTable>> GetFirmwareAsync(CancellationToken ct = default)
    {
        Cache cache;
        lock (_gate)
        {
            cache = _cache;
        }

        return Task.Run(() => cache.Firmware.Value, ct).WaitAsync(ct);
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            // In-flight callers can finish, but can only populate the old generation.
            _cache = new Cache(_firmware);
        }
    }

    internal void Invalidate(HardwareCategory category)
    {
        lock (_gate)
        {
            _cache.Reads.Remove(category);
        }
    }

    private static StaticPartDetails Collect(HardwareCategory category, Value<SmbiosTable> firmware) => category switch
    {
        HardwareCategory.Cpu => CpuStaticDetails.Read(firmware),
        HardwareCategory.Memory => FirmwareStaticDetails.Memory(firmware),
        HardwareCategory.Board => FirmwareStaticDetails.Board(firmware),
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };
}

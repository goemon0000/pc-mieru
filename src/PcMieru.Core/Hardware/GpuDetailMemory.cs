using PcMieru.Core.Collection;

namespace PcMieru.Core.Hardware;

/// <summary>One PDH gauge sample. Uses the same adapter instance parser and physical-adapter aggregation as the GUI.</summary>
internal sealed record GpuDetailMemory(DateTimeOffset TakenAtUtc, GpuAggregator Memory, ValueStatus DedicatedState, ValueStatus SharedState)
{
    private const string Source = "PDH GPU Adapter Memory";

    public static GpuDetailMemory Read(CancellationToken ct)
    {
        using var query = new PdhQuery();
        var memory = new GpuAggregator(trackProcesses: false);
        if (!query.IsOpen)
        {
            var status = Failure(query.OpenStatus);
            return new(DateTimeOffset.UtcNow, memory, status, status);
        }

        var dedicated = query.Add(@"\GPU Adapter Memory(*)\Dedicated Usage", out var dedicatedStatus);
        var shared = query.Add(@"\GPU Adapter Memory(*)\Shared Usage", out var sharedStatus);
        ct.ThrowIfCancellationRequested();
        var statusCollect = query.Collect(out var fileTime);
        // PdhCollectQueryDataWithTime returns a FILETIME in local time, not UTC (CpuLiveSession.PdhTimeToUtc explains).
        var utc = CpuLiveSession.PdhTimeToUtc(fileTime, TimeZoneInfo.Local, DateTimeOffset.UtcNow);
        var reader = new PdhArrayReader();
        return new(utc, memory, ReadGauge(dedicated, dedicatedStatus, true), ReadGauge(shared, sharedStatus, false));

        ValueStatus ReadGauge(nint counter, uint openStatus, bool isDedicated)
        {
            if (counter == 0 || statusCollect != Pdh.Success)
            {
                return Failure(counter == 0 ? openStatus : statusCollect);
            }
            if (!reader.Read(counter, ct))
            {
                return Failure(reader.Status);
            }
            for (var i = 0; i < reader.Count; i++)
            {
                if (reader.TryGet(i, out var name, out var value, out var status))
                {
                    memory.AddAdapterMemory(name, value, status, dedicated: isDedicated);
                }
            }
            return ValueStatus.Ok;
        }
    }

    public (Value<long> Dedicated, Value<long> Shared) For(string? luid)
    {
        var usage = GpuCounterName.TryParseAdapter(luid + "_phys_0", out var number, out _)
            ? Memory.Adapters.GetValueOrDefault(number) : null;
        return (Make(usage?.DedicatedUsed, DedicatedState), Make(usage?.SharedUsed, SharedState));
    }

    private static Value<long> Make(long? bytes, ValueStatus status) => bytes is { } value
        ? Value.Ok(value, Source)
        : Value.Missing<long>(status == ValueStatus.Ok ? ValueStatus.Unsupported : status, Source);

    private static ValueStatus Failure(uint status) => status switch
    {
        5 or 0x80070005 or 0xC0000BDB => ValueStatus.Denied,
        0xC0000BFE or 0x800007DB or 1460 or 0x800705B4 => ValueStatus.Timeout,
        Pdh.NoInstance or 0xC0000BB8 or 0xC0000BB9 or 0xC0000BDF => ValueStatus.Unsupported,
        _ => ValueStatus.Error,
    };
}

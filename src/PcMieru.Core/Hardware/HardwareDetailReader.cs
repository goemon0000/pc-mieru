using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Smbios;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Hardware;

internal sealed partial class HardwareDetailReader : IReadOnlyHardwareDetails
{
    private readonly IHardwareProvider _hardware;
    private readonly ISensorClient _sensors;
    private readonly PcMieruOptions _options;
    private readonly SemaphoreSlim _worker = new(1, 1);
    private readonly byte[] _idSecret = RandomNumberGenerator.GetBytes(32);
    private readonly Dictionary<HardwareCategory, (string Signature, long Generation)> _topologies = [];
    private long _generation;
    private long? _sleepStamp;
    private StaticPartsSession? _static;
    private Value<bool>? _uefi;
    private Value<IReadOnlyList<GpuHardware>>? _staticGpus;

    // Leave time for the MCP projection, redactor and encoding. A native call already on the stack
    // retains the worker slot until it comes back, even if its MCP caller has timed out.
    private static readonly TimeSpan AcquisitionBudget = TimeSpan.FromMilliseconds(7200);

    private readonly Func<StaticPartsSession>? _newSession;
    private readonly Func<Value<SmbiosTable>, SerialMatcher> _serialsOf;

    internal HardwareDetailReader(IHardwareProvider hardware, ISensorClient sensors, PcMieruOptions options,
        Func<StaticPartsSession>? newSession = null, Func<Value<SmbiosTable>, SerialMatcher>? serialsOf = null)
    {
        _hardware = hardware;
        _sensors = sensors;
        _options = options;
        _newSession = newSession;
        _serialsOf = serialsOf ?? FirmwareSerials;
    }

    public async Task<HardwareDetailPage> ReadAsync(HardwareDetailQuery query, CancellationToken ct = default)
    {
        if (!await _worker.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return new(_options.Clock(), Interlocked.Read(ref _generation), ValueStatus.Timeout, []);
        }

        var pending = Task.Run(async () =>
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(AcquisitionBudget);
                try
                {
                    var page = await ReadCoreAsync(query, deadline.Token).ConfigureAwait(false);
                    return await WithSerialsAsync(query, page, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return new HardwareDetailPage(_options.Clock(), _generation, ValueStatus.Timeout, []);
                }
            }
            finally
            {
                _worker.Release();
            }
        });

        return await pending.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A detail page holds only whitelisted model fields and no serial number, so the tool that hides a serial copied into one of them needs the
    /// serials from here. They come from the firmware snapshot the page itself was made from (SMBIOS types 1, 2, 3, 4 and 17), which every static
    /// category has read by now: no further read, no new wait, nothing that can fail on its own. When the serials cannot be had after all, the
    /// text values of the page are hidden whole instead of passed on unchecked.
    /// </summary>
    private async Task<HardwareDetailPage> WithSerialsAsync(HardwareDetailQuery query, HardwareDetailPage page, CancellationToken ct)
    {
        // The GPU and live CPU pages carry no firmware text, and have no firmware snapshot to take serials from.
        var fromFirmware = query.Category is HardwareCategory.Cpu or HardwareCategory.Memory or HardwareCategory.Board
            && !(query.Category == HardwareCategory.Cpu && query.View == HardwareDetailView.Live);
        if (!fromFirmware || page.Items.Count == 0)
        {
            return page;
        }

        try
        {
            if (_static is { } session && await session.GetFirmwareAsync(ct).ConfigureAwait(false) is { Data: not null } firmware)
            {
                return page with { Serials = _serialsOf(firmware) };
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // fall through: hide, do not guess
        }

        foreach (var item in page.Items)
        {
            HideTextValues(item.Fields, query.Category);
        }
        return page;
    }

    // The SMBIOS fields that hold a serial number: type 1 (system), 2 (board), 3 (chassis) and 4 (processor) at their own offsets, type 17 (memory device).
    internal static SerialMatcher FirmwareSerials(Value<SmbiosTable> firmware)
    {
        var serials = new List<string>();
        foreach (var structure in firmware.Data?.Structures ?? [])
        {
            var offset = structure.Type switch { 1 or 2 or 3 => 0x07, 4 => 0x20, 17 => 0x18, _ => -1 };
            if (offset >= 0 && structure.Str(offset) is { } serial)
            {
                serials.Add(serial);
            }
        }

        return SerialMatcher.FromSerials(serials);
    }

    /// <summary>The words of a reading ("value") replaced whole. Numbers and flags are not text a serial can be copied into, and stay.</summary>
    private static void HideTextValues(JsonObject fields, HardwareCategory category)
    {
        foreach (var (key, reading) in fields.ToArray())
        {
            // The CPU page has one firmware string, the socket; its other text comes from CPUID, not from SMBIOS.
            if (category == HardwareCategory.Cpu && key != "socket")
            {
                continue;
            }

            if (reading is JsonObject field && field["reading"] is JsonObject value && value["value"] is JsonValue text
                && text.TryGetValue<string>(out _))
            {
                value["value"] = SimpleRedactor.Placeholder;
            }
        }
    }

    private Task<HardwareDetailPage> ReadCoreAsync(HardwareDetailQuery query, CancellationToken ct)
    {
        RefreshAfterResume();
        return (query.Category, query.View) switch
        {
            (HardwareCategory.Gpu, _) => ReadGpusAsync(query, ct),
            (HardwareCategory.Cpu, HardwareDetailView.Live) => ReadCpuLiveAsync(query, ct),
            _ => ReadStaticAsync(query, ct),
        };
    }

    private async Task<HardwareDetailPage> ReadStaticAsync(HardwareDetailQuery query, CancellationToken ct)
    {
        var category = query.Category;
        var cpus = category == HardwareCategory.Cpu ? ReadLogicalCpus() : [];
        var signature = category == HardwareCategory.Memory ? MemorySignature() : CpuSignature(cpus);
        var (generation, changed) = Track(category, signature);
        if (changed && query.Offset > 0)
        {
            return new(_options.Clock(), generation, ValueStatus.Gone, []);
        }
        _static ??= _newSession?.Invoke() ?? (_options.ForceFakes ? FakeStaticParts.CreateSession() : new StaticPartsSession());
        ct.ThrowIfCancellationRequested();
        // The MCP waiter is cancellable. Keep this worker occupied until an already
        // started native firmware/topology read releases its slot.
        var details = await _static.GetAsync(category).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        HardwareDetailItem[] items;
        int? nextOffset;
        if (category == HardwareCategory.Memory)
        {
            var slots = details.Sections.Where(s => s.Id.StartsWith("slot.", StringComparison.Ordinal)).ToArray();
            if (slots.Length == 0 && details.Sections.SingleOrDefault()?.Fields.SingleOrDefault()?.Value is { } missing)
            {
                return new(_options.Clock(), generation, missing.Status, []);
            }

            var selected = Select(query, generation, slots, s => s.Id);
            items = Map(selected.Rows, "memorySlot", s => HardwareDetailFields.StaticParts(category, details, s));
            nextOffset = selected.NextOffset;
        }
        else
        {
            var packages = details.Fields.FirstOrDefault(f => f.Key == "packageCount")?.Value.Data?.Int32;
            if (category == HardwareCategory.Cpu && packages is not > 0)
            {
                var state = details.Fields.FirstOrDefault(f => f.Key == "packageCount")?.Value.Status ?? ValueStatus.Unsupported;
                return new(_options.Clock(), generation, state, []);
            }

            var sockets = Enumerable.Range(0, packages ?? 1).ToArray();
            var selected = Select(query, generation, sockets, i => "static:" + i);
            items = Map(selected.Rows, category == HardwareCategory.Cpu ? "cpuSocket" : "board", _ =>
            {
                var fields = HardwareDetailFields.StaticParts(category, details, unmappedSocket: packages > 1);
                if (category == HardwareCategory.Board)
                {
                    _uefi ??= _options.ForceFakes ? Value.Ok(true, "fake") : BoardCollector.UefiBoot();
                    fields.Add("uefiBoot", _uefi.Value);
                }
                return fields;
            });
            nextOffset = selected.NextOffset;
        }

        ct.ThrowIfCancellationRequested();
        if (RefreshAfterResume() || category == HardwareCategory.Cpu && !VerifyCpu(cpus))
        {
            return new(_options.Clock(), _generation, ValueStatus.Gone, []);
        }
        if (category == HardwareCategory.Memory)
        {
            var after = MemorySignature();
            if (after != signature)
            {
                var (newGeneration, _) = Track(category, after);
                return new(_options.Clock(), newGeneration, ValueStatus.Gone, []);
            }
        }

        return Page(query, generation, items, nextOffset);
    }

    private bool RefreshAfterResume()
    {
        if (_options.ForceFakes || !Win32.QueryUnbiasedInterruptTime(out var awake))
        {
            return false;
        }
        var stamp = Environment.TickCount64 - (long)(awake / 10_000);
        var resumed = _sleepStamp is { } before && stamp - before > 64;
        _sleepStamp = resumed || _sleepStamp is null ? stamp : Math.Min(stamp, _sleepStamp.Value);
        if (resumed)
        {
            foreach (var category in _topologies.Keys.ToArray())
            {
                _topologies[category] = (_topologies[category].Signature, ++_generation);
            }
            _static = null;
            _uefi = null;
            _staticGpus = null;
            _restartPagination.UnionWith(_topologies.Keys);
        }
        return resumed;
    }

    private readonly HashSet<HardwareCategory> _restartPagination = [];

    private (long Generation, bool Changed) Track(HardwareCategory category, string signature)
    {
        var had = _topologies.TryGetValue(category, out var prior);
        if (had && prior.Signature == signature)
        {
            return (prior.Generation, _restartPagination.Contains(category));
        }
        var generation = ++_generation;
        _topologies[category] = (signature, generation);
        if (had)
        {
            _restartPagination.Add(category);
            if (category == HardwareCategory.Cpu)
            {
                _static?.Invalidate(HardwareCategory.Cpu);
            }
            if (category == HardwareCategory.Memory)
            {
                // The new slot collection needs a new firmware snapshot as well.
                _static = null;
            }
            if (category == HardwareCategory.Gpu)
            {
                _staticGpus = null;
            }
        }
        return (generation, had);
    }

    private IReadOnlyList<LogicalCpu> ReadLogicalCpus() => _options.ForceFakes
        ? Enumerable.Range(0, 32).Select(i => new LogicalCpu(i, 0, (byte)i, i / 2, 0)).ToArray()
        : LogicalCpuMap.ReadVerified();

    private static string CpuSignature(IReadOnlyList<LogicalCpu> cpus) =>
        string.Join(";", cpus.Select(c => FormattableString.Invariant($"{c.Group}:{c.Number}:{c.Core}:{c.EfficiencyClass}")));

    private string MemorySignature()
    {
        if (_options.ForceFakes)
        {
            return "fake";
        }
        var memory = new Kernel32.MemoryStatusEx { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Kernel32.MemoryStatusEx>() };
        _ = Kernel32.GetPhysicallyInstalledSystemMemory(out var installed);
        _ = Kernel32.GlobalMemoryStatusEx(ref memory);
        return FormattableString.Invariant($"{installed}:{memory.TotalPhys}");
    }

    private bool VerifyCpu(IReadOnlyList<LogicalCpu> before)
    {
        var after = ReadLogicalCpus();
        if (after.SequenceEqual(before))
        {
            return true;
        }
        Track(HardwareCategory.Cpu, CpuSignature(after));
        return false;
    }

    private HardwareDetailPage Page(HardwareDetailQuery query, long generation, HardwareDetailItem[] items, int? nextOffset,
        DateTimeOffset? taken = null)
    {
        if (query.DeviceId is null)
        {
            _restartPagination.Remove(query.Category);
        }
        return new(taken ?? _options.Clock(), generation,
            query.DeviceId is not null && items.Length == 0 ? ValueStatus.Gone : ValueStatus.Ok, items, nextOffset);
    }

    private (IReadOnlyList<(string Id, T Row)> Rows, int? NextOffset) Select<T>(HardwareDetailQuery query, long generation,
        IReadOnlyList<T> rows, Func<T, string> rawKey)
    {
        string Id(T row) => Convert.ToHexString(HMACSHA256.HashData(_idSecret,
            Encoding.UTF8.GetBytes(FormattableString.Invariant($"{query.Category}:{generation}:{rawKey(row)}"))));
        if (query.DeviceId is { } requested)
        {
            return (rows.Select(row => (Id: Id(row), Row: row)).Where(pair => pair.Id == requested).ToArray(), null);
        }
        var offset = query.Offset;
        return (rows.Skip(offset).Take(query.Limit).Select(row => (Id(row), row)).ToArray(),
            offset + query.Limit < rows.Count ? offset + query.Limit : null);
    }

    private static HardwareDetailItem[] Map<T>(IEnumerable<(string Id, T Row)> rows, string kind, Func<T, HardwareDetailFields> project) =>
        rows.Select(r => new HardwareDetailItem(r.Id, kind, project(r.Row).Fields)).ToArray();
}

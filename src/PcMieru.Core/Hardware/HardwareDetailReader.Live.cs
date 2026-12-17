using System.Diagnostics;
using PcMieru.Core.Collection;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Hardware;

internal sealed partial class HardwareDetailReader
{
    private int _thermalInFlight;

    private async Task<HardwareDetailPage> ReadCpuLiveAsync(HardwareDetailQuery query, CancellationToken ct)
    {
        var cpus = ReadLogicalCpus();
        var (generation, changed) = Track(HardwareCategory.Cpu, CpuSignature(cpus));
        if (changed && query.Offset > 0)
        {
            return new(_options.Clock(), generation, ValueStatus.Gone, []);
        }
        var targets = new LogicalCpu?[] { null }.Concat(cpus).ToArray();
        var selected = Select(query, generation, targets,
            c => c is null ? "cpu:aggregate" : FormattableString.Invariant($"cpu:logical:{c.Group}:{c.Number}"));
        if (selected.Rows.Count == 0)
        {
            return Page(query, generation, [], selected.NextOffset);
        }

        var sample = _options.ForceFakes ? FakeCpuLive()
            : await SampleCpuAsync(selected.Rows.Any(r => r.Row is null), ct).ConfigureAwait(false);
        if (RefreshAfterResume() || !VerifyCpu(cpus))
        {
            return new(_options.Clock(), _generation, ValueStatus.Gone, []);
        }

        var items = selected.Rows.Select(r => new HardwareDetailItem(r.Id,
            r.Row is null ? "cpuAggregate" : "logicalCpu", CpuFields(sample, r.Row).Fields)).ToArray();
        return Page(query, generation, items, selected.NextOffset, sample.ClockState.CollectedUtc);
    }

    private async Task<CpuLiveSample> SampleCpuAsync(bool readThermal, CancellationToken ct)
    {
        var thermal = readThermal ? SampleThermalAsync(ct) : null;
        using var cpu = new CpuLiveSession();
        var read = new CpuLiveRead(static () => Environment.TickCount64);
        CpuLiveSample sample;
        try
        {
            _ = cpu.Sample(ct, read);
            if (read.Expired)
            {
                throw new TimeoutException();
            }
            await Task.Delay(CpuLiveSession.Period, ct).ConfigureAwait(false);
            sample = cpu.Sample(ct, read);
            if (read.Expired)
            {
                throw new TimeoutException();
            }
        }
        catch (TimeoutException)
        {
            var stamp = DateTimeOffset.UtcNow;
            sample = new([], new("cpu:logical", stamp, 0, Value.Missing<double>(ValueStatus.Timeout, CpuLiveRules.ClockSource)),
                new("cpu:packages", stamp, 0, Value.Missing<double>(ValueStatus.Timeout, CpuLiveRules.PowerSource)), [],
                new("acpi:zones", stamp, 0, Value.NotCollected<double>(CpuThermalZones.Source)));
        }

        if (thermal is not null)
        {
            var (state, zones) = await thermal.ConfigureAwait(false);
            sample = sample with { ThermalZoneState = state, ThermalZones = zones };
        }
        return sample;
    }

    private async Task<(CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)> SampleThermalAsync(CancellationToken ct)
    {
        static (CpuLiveValue, IReadOnlyList<CpuLiveValue>) Missing(ValueStatus status) =>
            (new("acpi:zones", DateTimeOffset.UtcNow, 0, Value.Missing<double>(status, CpuThermalZones.Source)), []);
        if (Interlocked.Exchange(ref _thermalInFlight, 1) != 0)
        {
            return Missing(ValueStatus.Timeout);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2.5));
        var token = deadline.Token;
        var read = new CpuLiveRead(static () => Environment.TickCount64);
        var pending = Task.Run(() =>
        {
            try
            {
                var answer = CpuThermalZones.Read(token, read);
                return read.Expired ? Missing(ValueStatus.Timeout) : answer;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return Missing(ValueStatus.Timeout);
            }
            finally
            {
                Interlocked.Exchange(ref _thermalInFlight, 0);
            }
        });
        try
        {
            return await pending.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return Missing(ValueStatus.Timeout);
        }
    }

    private CpuLiveSample FakeCpuLive()
    {
        var now = new DateTimeOffset(_options.Clock());
        return new([], new("cpu:logical", now, 2000, Value.Unsupported<double>("fake", "mapping")),
            new("cpu:packages", now, 2000, Value.Ok(0d, "fake")), [],
            new("acpi:zones", now, 0, Value.Unsupported<double>("fake")));
    }

    private static HardwareDetailFields CpuFields(CpuLiveSample sample, LogicalCpu? cpu)
    {
        var fields = new HardwareDetailFields();
        var clock = sample.ClockState;
        if (cpu is not null)
        {
            fields.Add("processorGroup", Value.Ok((int)cpu.Group, "winapi"));
            fields.Add("logicalProcessor", Value.Ok((int)cpu.Number, "winapi"));
            fields.Add("physicalCore", Value.Ok(cpu.Core, "winapi"));
            fields.Add("efficiencyClass", Value.Ok((int)cpu.EfficiencyClass, "winapi"));
            clock = sample.Clocks.FirstOrDefault(c => c.Group == cpu.Group && c.Number == cpu.Number)?.ClockMhz ?? clock;
            fields.Add("coreTemperatureCelsius", sample.CoreTemperatureC);
        }
        else
        {
            var power = sample.PackagePowerWatts;
            fields.Add("packagePowerWatts", power with { Measurement = power.Measurement.IsOk
                ? power.Measurement with { Detail = "packageSum" } : power.Measurement });
            fields.Add("packageTemperatureCelsius", sample.PackageTemperatureC);
            fields.Add("acpiThermalZoneCount", sample.ThermalZoneState);
            for (var i = 0; i < sample.ThermalZones.Count; i++)
            {
                fields.Add(FormattableString.Invariant($"acpiThermalZoneCelsius.{i + 1}"), sample.ThermalZones[i]);
            }
        }
        fields.Add("effectiveClockMhz", clock);
        fields.Add("instantaneousClockMhz", sample.InstantaneousClockMhz);
        fields.Add("currentMultiplier", sample.CurrentMultiplier);
        fields.Add("distanceToTjMaxCelsius", sample.DistanceToTjMaxC);
        return fields;
    }

    private async Task<HardwareDetailPage> ReadGpusAsync(HardwareDetailQuery query, CancellationToken ct)
    {
        var live = query.View == HardwareDetailView.Live;
        var scan = _options.ForceFakes ? null : Dxgi.EnumerateChecked(out _);
        if (!_options.ForceFakes && scan is not { Complete: true })
        {
            return new(_options.Clock(), _generation, ValueStatus.Error, []);
        }

        var adapters = scan?.Adapters.Where(a => !a.IsSoftware).OrderBy(a => a.LuidText, StringComparer.Ordinal).ToArray() ?? [];
        var signature = GpuSignature(adapters);
        var (generation, changed) = Track(HardwareCategory.Gpu, signature);
        if (changed && query.Offset > 0)
        {
            return new(_options.Clock(), generation, ValueStatus.Gone, []);
        }
        var gpus = _options.ForceFakes ? (await _hardware.GetAsync(HardwareCategory.Gpu, ct).ConfigureAwait(false)).Gpus
            : !live && _staticGpus is { } cached ? cached : GpuCollector.Collect(adapters, requireUniquePnp: true);
        var gpuFactsAt = new DateTimeOffset(_options.Clock());
        if (!gpus.TryGet(out var found))
        {
            return new(_options.Clock(), generation, gpus.Status, []);
        }

        var selected = Select(query, generation, found, g => g.Luid.Data ?? string.Empty);
        if (!live && _staticGpus is null && selected.Rows.Count > 0)
        {
            // The existing base frame supplies VBIOS and static vendor metadata. Only the live
            // path below asks SensorHost for its extra telemetry.
            using var vendorBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            vendorBudget.CancelAfter(TimeSpan.FromSeconds(5));
            Value<IReadOnlyList<GpuSensorReading>> vendor;
            try
            {
                vendor = await _sensors.ReadGpuAsync(vendorBudget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                vendor = Value.Missing<IReadOnlyList<GpuSensorReading>>(ValueStatus.Timeout, "sensorhost");
            }
            gpus = _options.ForceFakes ? gpus : PcMieru.Core.Hardware.Sensors.GpuSensorMerge.Apply(gpus, vendor);
            if (vendor.IsOk || _options.ForceFakes || vendor.Status == ValueStatus.Unsupported)
            {
                _staticGpus = gpus;
            }
            selected = Select(query, generation, gpus.Data!, g => g.Luid.Data ?? string.Empty);
        }

        HardwareDetailItem[] items;
        if (live && selected.Rows.Count > 0)
        {
            var usage = _options.ForceFakes ? null : GpuDetailMemory.Read(ct);
            var vendorTime = TimeSpan.FromSeconds(5.5);
            var vendorStart = Stopwatch.GetTimestamp();
            using var vendorBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            vendorBudget.CancelAfter(vendorTime);
            var rows = new List<HardwareDetailItem>(selected.Rows.Count);
            for (var i = 0; i < selected.Rows.Count; i++)
            {
                var (id, gpu) = selected.Rows[i];
                using var perGpuBudget = CancellationTokenSource.CreateLinkedTokenSource(vendorBudget.Token);
                // Reuse time saved by earlier reads without letting one GPU consume the whole page budget.
                var remaining = vendorTime - Stopwatch.GetElapsedTime(vendorStart);
                if (remaining <= TimeSpan.Zero)
                {
                    perGpuBudget.Cancel();
                }
                else
                {
                    perGpuBudget.CancelAfter(remaining / (selected.Rows.Count - i));
                }
                var fields = await GpuLiveFieldsAsync(gpu, gpuFactsAt, usage, perGpuBudget.Token).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                rows.Add(new(id, "gpu", fields.Fields));
            }
            items = rows.ToArray();
        }
        else
        {
            items = Map(selected.Rows, "gpu", GpuStaticFields);
        }

        if (RefreshAfterResume())
        {
            return new(_options.Clock(), _generation, ValueStatus.Gone, []);
        }
        if (!_options.ForceFakes)
        {
            var after = Dxgi.EnumerateChecked(out _);
            if (after is not { Complete: true })
            {
                return new(_options.Clock(), generation, ValueStatus.Error, []);
            }
            var latest = GpuSignature(after.Adapters.Where(a => !a.IsSoftware).OrderBy(a => a.LuidText, StringComparer.Ordinal));
            if (latest != signature)
            {
                var (newGeneration, _) = Track(HardwareCategory.Gpu, latest);
                return new(_options.Clock(), newGeneration, ValueStatus.Gone, []);
            }
        }
        ct.ThrowIfCancellationRequested();
        return Page(query, generation, items, selected.NextOffset);
    }

    private static string GpuSignature(IEnumerable<DxgiAdapter> adapters) =>
        string.Join(";", adapters.Select(a => FormattableString.Invariant($"{a.LuidText}:{a.VendorId}:{a.DeviceId}:{a.SubsystemId}:{a.Revision}")));

    private static HardwareDetailFields GpuStaticFields(GpuHardware gpu)
    {
        var fields = new HardwareDetailFields();
        fields.Add("name", gpu.Name);
        fields.Add("vendor", gpu.Vendor);
        fields.Add("kind", gpu.Details?.Kind ?? Value.Unsupported<string>("dxgi"));
        fields.Add("detachable", gpu.Details?.Detachable ?? KmtAdapterInfo.ReadDetachable(null));
        fields.Add("pciId", gpu.PciId);
        fields.Add("driverVersion", gpu.DriverVersion);
        fields.Add("vbios", gpu.Vbios);
        fields.Add("dedicatedBytes", gpu.DedicatedBytes);
        fields.Add("sharedBytes", gpu.SharedBytes);
        fields.Add("vramType", Value.Unsupported<string>("sensorhost", "liveOnly"));
        fields.Add("pcieMaxGeneration", gpu.Details?.PcieMaxGeneration ?? Value.Unsupported<int>("setupapi"));
        fields.Add("pcieMaxWidthLanes", gpu.Details?.PcieMaxWidth ?? Value.Unsupported<int>("setupapi"));
        return fields;
    }

    private async Task<HardwareDetailFields> GpuLiveFieldsAsync(GpuHardware gpu, DateTimeOffset gpuFactsAt,
        GpuDetailMemory? usage, CancellationToken ct)
    {
        var reading = await ReadGpuOnceAsync(gpu, ct).ConfigureAwait(false);
        var detail = reading.Reading;
        var now = _options.Clock();
        DateTimeOffset? taken = detail is null ? null : new DateTimeOffset(now)
            - TimeSpan.FromMilliseconds(Math.Max(0, MonotonicClock.NowMicroseconds() - detail.CapturedMonotonicUs) / 1000);
        var interval = detail?.IntervalMs;
        var fields = new HardwareDetailFields();

        // A GPU whose detail the breaker switched off says so (a fixed word), instead of the generic "unavailableFromSource".
        Value<T> Vendor<T>(Value<T>? value) => value ?? Value.Missing<T>(reading.Status, "sensorhost", reading.IsDetailDisabled ? "detailDisabled" : null);
        void AddVendor<T>(string key, Value<T>? value) => fields.Add(key, Vendor(value), taken, interval);
        void AddLink(string key, Value<int> windows, Value<int>? vendor)
        {
            if (windows.IsOk || windows.Status == ValueStatus.Denied)
            {
                fields.Add(key, windows, gpuFactsAt);
            }
            else
            {
                AddVendor(key, vendor ?? (reading.Status == ValueStatus.Unsupported && !reading.IsDetailDisabled ? windows : null));
            }
        }

        AddLink("pcieGeneration", gpu.PcieGeneration, detail?.PcieGeneration);
        AddLink("pcieWidthLanes", gpu.PcieWidth, detail?.PcieWidth);
        var maxScope = detail?.PcieMaxScope switch
        {
            GpuDetailReading.ScopeDevice => "deviceMaximum",
            GpuDetailReading.ScopeLink => "linkMaximum",
            _ => null,
        };
        if (maxScope is not null && detail is not null)
        {
            AddVendor<int>("pcieMaxGeneration", detail.PcieMaxGeneration with { Detail = maxScope });
            AddVendor<int>("pcieMaxWidthLanes", detail.PcieMaxWidth with { Detail = maxScope });
        }
        else
        {
            fields.Add("pcieMaxGeneration", gpu.Details?.PcieMaxGeneration ?? Value.Unsupported<int>("setupapi"));
            fields.Add("pcieMaxWidthLanes", gpu.Details?.PcieMaxWidth ?? Value.Unsupported<int>("setupapi"));
        }
        AddVendor("pcieDeviceMaxGeneration", detail?.PcieDeviceMaxGeneration);
        AddVendor("graphicsClockMhz", detail?.GpuClockMhz);
        AddVendor("memoryClockMhz", detail?.MemoryClockMhz);
        AddVendor("vramType", detail?.VramType);
        var memory = usage?.For(gpu.Luid.Data);
        fields.Add("dedicatedUsedBytes", memory?.Dedicated ?? Value.Unsupported<long>("pdh"), usage?.TakenAtUtc);
        fields.Add("sharedUsedBytes", memory?.Shared ?? Value.Unsupported<long>("pdh"), usage?.TakenAtUtc);
        AddVendor<long>("vendorUsedBytes", detail?.MemoryUsedBytes is { } used ? used with { Detail = "vendorDeviceScope" } : null);
        AddVendor<long>("vendorTotalBytes", detail?.MemoryTotalBytes is { } total ? total with { Detail = "vendorDeviceScope" } : null);
        AddVendor("fanTargetPercent", detail?.FanTargetPercent);
        AddVendor("fanTargetRpm", detail?.FanTargetRpm);
        fields.Add("fanActualPercent", Value.Unsupported<double>("sensorhost", "fanActualUnavailable"));
        AddVendor("fanActualRpm", gpu.Vendor.Data == "NVIDIA"
            ? Value.Unsupported<double>("nvml", "fanActualUnavailable") : detail?.FanMeasuredRpm);
        AddVendor("powerWatts", detail?.GpuPowerWatts);
        AddVendor("boardPowerWatts", detail?.BoardPowerWatts);
        AddVendor("powerLimitWatts", detail?.PowerLimitWatts);
        AddVendor("temperatureCelsius", detail?.TemperatureC);
        AddVendor("hotspotCelsius", detail?.HotspotC);
        return fields;
    }

    private async Task<GpuDetailView> ReadGpuOnceAsync(GpuHardware gpu, CancellationToken ct)
    {
        if (_sensors is not IFramedSensorClient framed)
        {
            return new(null, ValueStatus.Unsupported, "", null);
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var intel = gpu.PciId.Data?.StartsWith("8086:", StringComparison.Ordinal) == true
                && framed is SensorHostClient;
            string? id;
            if (intel)
            {
                id = gpu.Luid.Data;
            }
            else
            {
                var initial = await framed.ReadGpuFramedAsync(ct).ConfigureAwait(false);
                if (!initial.Gpus.TryGet(out var available))
                {
                    return new(null, initial.Gpus.Status, "", initial.Origin);
                }
                id = PcMieru.Core.Hardware.Sensors.GpuSensorMerge.FindId(gpu.Luid.Data, gpu.Details?.PciLocation.Data, available);
            }

            if (id is null)
            {
                return new(null, ValueStatus.Unsupported, "", null);
            }

            var requestedAt = MonotonicClock.NowMicroseconds();
            framed.SetGpuDetail(id);
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = intel && framed is SensorHostClient host
                        ? await host.ReadIntelGpuDetailAsync(id, ct).ConfigureAwait(false)
                        : await framed.ReadGpuDetailAsync(id, ct).ConfigureAwait(false);
                    if (result is { Status: ValueStatus.Ok, Reading: { } data } && data.CapturedMonotonicUs >= requestedAt)
                    {
                        return result;
                    }
                    if (result.Status is not (ValueStatus.NotCollected or ValueStatus.Ok))
                    {
                        return result;
                    }
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                framed.SetGpuDetail(null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(null, ValueStatus.Timeout, "", null);
        }
    }
}

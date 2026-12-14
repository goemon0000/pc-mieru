using PcMieru.Core.Collection;
using Xunit.Abstractions;

namespace PcMieru.Core.Tests.Collection;

public sealed class CpuLiveTests(ITestOutputHelper output)
{
    [Fact]
    public void Same_instance_and_a_stable_verified_reference_are_required_and_boost_is_uncapped()
    {
        var bases = Rows(new("0,0", 3200, 0), new("0,1", 4500, 1));
        var perf = Rows(new("0,1", 130, 1), new("0,0", 80, 0));
        var crossInstance = Rows(new PdhValue("0,0", 130, 1));
        Assert.Equal(5850, CpuLiveRules.Estimate("0,1", 4500, bases, bases, perf, 2000).Data);
        Assert.Equal(2560, CpuLiveRules.Estimate("0,0", 3200, bases, bases, perf, 2000).Data);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,1", 4500, bases, bases, crossInstance, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate("0,1", null, bases, bases, perf, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate("0,1", 3200, bases, bases, perf, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate(null, 4500, bases, bases, perf, 2000).Status);
        var changed = Rows(new PdhValue("0,1", 4501, 0));
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.Estimate("0,1", 4500, bases, changed, perf, 2000).Status);
    }

    [Fact]
    public void Invalid_status_on_either_counter_or_point_duplicate_instances_and_zero_interval_do_not_estimate()
    {
        var bases = Rows(new PdhValue("0,0", 3200, 0));
        var perf = Rows(new PdhValue("0,0", 80, 0));
        var badFrequency = Rows(new PdhValue("0,0", 3200, 0xC0000BBA));
        var badPerf = Rows(new PdhValue("0,0", 80, 0xC0000BBA));
        var duplicates = Rows(new("0,0", 80, 0), new("0,0", 120, 0));
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, badFrequency, bases, perf, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, badFrequency, perf, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, bases, badPerf, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, bases, duplicates, 2000).Status);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.Estimate("0,0", 3200, bases, bases, perf, 0).Status);
        Assert.Equal(ValueStatus.Ok, CpuLiveRules.Estimate("0,0", 3200, bases, bases, Rows(new PdhValue("0,0", 0, 1)), 2000).Status);
    }

    [Theory]
    [InlineData("12,0", "12,1")]
    [InlineData("3,63", "8,0")]
    public void Reversed_node_assignment_cannot_identify_logical_cpus(string instanceForSecondCpu, string instanceForFirstCpu)
    {
        var performance = new PdhValue[] { new(instanceForFirstCpu, 105, 0), new(instanceForSecondCpu, 70, 0), new("_Total", 88, 0) };
        var state = CpuLiveSession.ClockReadingState(0, 0, 0, false);
        var instances = CpuLiveRules.InstanceClocks(Rows(performance), state, DateTimeOffset.UtcNow, 2000);

        var logical = CpuLiveRules.LogicalClockState(state);
        Assert.Equal(ValueStatus.Unsupported, logical.Status);
        Assert.Equal("mapping", logical.Detail);
        Assert.Equal(2, instances.Length);
        Assert.All(instances, row =>
        {
            Assert.Equal(ValueStatus.Unsupported, row.ClockMhz.Measurement.Status);
            Assert.Equal("mapping", row.ClockMhz.Measurement.Detail);
            Assert.Null(row.ClockMhz.Quality);
        });
        Assert.Equal(70, instances.Single(row => row.PdhInstance == instanceForSecondCpu).PerformancePercent.Measurement.Data);
        var first = instances.Single(row => row.PdhInstance == instanceForFirstCpu);
        Assert.Equal($"pdh:processor:{instanceForFirstCpu}", first.PerformancePercent.TargetId);
        Assert.Equal(105, first.PerformancePercent.Measurement.Data);
        Assert.Equal(CpuLiveRules.PerformanceSource, first.PerformancePercent.Measurement.Source);
    }

    [Theory]
    [InlineData(0xC0000BB9u, 0x800007D5u, 0u, true, ValueStatus.Unsupported)]
    [InlineData(0xC0000BDBu, 0x800007D5u, 0u, true, ValueStatus.Denied)]
    [InlineData(0u, 0u, 0xC0000BFEu, false, ValueStatus.Timeout)]
    [InlineData(0u, 0xC0000BFEu, 0u, true, ValueStatus.Timeout)]
    [InlineData(0u, 0u, 0x800007D5u, true, ValueStatus.NotCollected)]
    [InlineData(0u, 0u, 0x800007D5u, false, ValueStatus.Error)]
    [InlineData(0u, 0x800007D5u, 0u, false, ValueStatus.Error)]
    public void Pdh_reports_add_failure_denial_timeout_and_missing_baseline_separately(
        uint add, uint collect, uint performance, bool noBaseline, ValueStatus expected)
    {
        Assert.Equal(expected, CpuLiveSession.ClockReadingState(add, collect, performance, noBaseline).Status);
    }

    [Theory]
    [InlineData(0xC0000BB8u, ValueStatus.Unsupported)]
    [InlineData(0xC0000BB9u, ValueStatus.Unsupported)]
    [InlineData(0x800007D1u, ValueStatus.Unsupported)]
    [InlineData(0xC0000BDBu, ValueStatus.Denied)]
    [InlineData(0x80070005u, ValueStatus.Denied)]
    [InlineData(0xC0000BFEu, ValueStatus.Timeout)]
    [InlineData(0x800007DBu, ValueStatus.Timeout)]
    [InlineData(0xC0000BBBu, ValueStatus.Error)]
    [InlineData(0xDEADBEEFu, ValueStatus.Error)]
    public void Pdh_add_status_distinguishes_missing_denied_timeout_and_error(uint status, ValueStatus expected)
    {
        Assert.Equal(expected, CpuLiveSession.ClockReadingState(status, 0x800007D5, 0, true).Status);
    }

    // The blocking read runs on a thread of its own: the test waits for it to be inside the blocked call, so a thread pool that other
    // tests have kept busy may be slow to start it but must not be able to make the wait run out first.
    private static Task OnOwnThread(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Pdh_add_returning_after_stop_closes_the_query_without_collecting(int blockedAdd)
    {
        using var stop = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var query = new BlockingPdhQuery(blockedAdd, entered, release);
        using var session = new CpuLiveSession(() => query);
        var read = OnOwnThread(() => session.Sample(stop.Token));
        try
        {
            Assert.True(entered.Wait(Pulse.SafetyNet), "the read never reached the blocked add"); // a hang guard, not a measurement
            stop.Cancel();
        }
        finally
        {
            release.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Equal(blockedAdd, query.Adds);
        Assert.Equal(0, query.Collects);
        Assert.True(query.Disposed);
    }

    [Fact]
    public async Task Wmi_connect_returning_after_stop_releases_objects_without_querying()
    {
        using var stop = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var service = new WmiService();
        var locator = new BlockingWmiLocator(service, entered, release);
        var released = new List<object>();
        var read = OnOwnThread(() => CpuThermalZones.Read(stop.Token, () => locator, value =>
        {
            if (value is not null)
            {
                released.Add(value);
            }
        }));
        try
        {
            Assert.True(entered.Wait(Pulse.SafetyNet), "the read never reached the blocked connect"); // a hang guard, not a measurement
            stop.Cancel();
        }
        finally
        {
            release.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Equal(0, service.Queries);
        Assert.Equal(new object[] { service, locator }, released);
    }

    [Theory]
    [InlineData(9, "2026-12-10T00:00:00Z")]
    [InlineData(0, "2026-12-10T09:00:00Z")]
    [InlineData(-5, "2026-12-10T14:00:00Z")]
    public void Pdh_collect_time_is_a_local_file_time(int offsetHours, string expectedUtc)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("fixture", TimeSpan.FromHours(offsetHours), "fixture", "fixture");
        // The same wall-clock face value that PDH writes when it is 09:00 on the wall clock.
        var pdh = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Unspecified).ToFileTimeUtc();
        var result = CpuLiveSession.PdhTimeToUtc(pdh, zone, DateTimeOffset.Parse("2026-12-10T12:00:00Z"));
        Assert.Equal(DateTimeOffset.Parse(expectedUtc), result);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Fact]
    public void Pdh_collect_time_uses_the_offset_in_force_when_the_sample_was_taken()
    {
        // US Pacific: clocks go back at 2026-11-01 09:00Z, so wall-clock 01:30 happens twice.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        var pdh = new DateTime(2026, 11, 1, 1, 30, 0, DateTimeKind.Unspecified).ToFileTimeUtc();
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T08:30:00Z"),
            CpuLiveSession.PdhTimeToUtc(pdh, zone, DateTimeOffset.Parse("2026-11-01T08:30:01Z")));
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T09:30:00Z"),
            CpuLiveSession.PdhTimeToUtc(pdh, zone, DateTimeOffset.Parse("2026-11-01T09:30:01Z")));
        // Summer and winter days of the same zone differ by the saving hour.
        var summer = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Unspecified).ToFileTimeUtc();
        Assert.Equal(DateTimeOffset.Parse("2026-07-01T19:00:00Z"),
            CpuLiveSession.PdhTimeToUtc(summer, zone, DateTimeOffset.Parse("2026-07-01T19:00:01Z")));
    }

    [Fact]
    public void Pdh_collect_time_that_is_missing_or_out_of_range_falls_back_to_now()
    {
        var now = DateTimeOffset.Parse("2026-12-10T00:00:00Z");
        Assert.Equal(now, CpuLiveSession.PdhTimeToUtc(0, TimeZoneInfo.Utc, now));
        Assert.Equal(now, CpuLiveSession.PdhTimeToUtc(long.MaxValue, TimeZoneInfo.Utc, now));
        // The last representable instant, in a zone behind UTC, is past the end once the offset is taken off.
        var west = TimeZoneInfo.CreateCustomTimeZone("f", TimeSpan.FromHours(-5), "f", "f");
        Assert.Equal(now, CpuLiveSession.PdhTimeToUtc(DateTime.MaxValue.ToFileTimeUtc(), west, now));
    }

    [Fact]
    public void Wmi_enumerator_com_object_is_released_when_the_loop_is_left_early()
    {
        using var stop = new CancellationTokenSource();
        var underlying = new object();
        var adapter = new AdapterEnumerator(underlying, stop);
        var service = new EnumeratingService(adapter);
        var released = new List<object>();
        Assert.ThrowsAny<OperationCanceledException>(() => CpuThermalZones.Read(stop.Token, () => new EnumeratingLocator(service), value =>
        {
            if (value is not null)
            {
                released.Add(value);
            }
        }));
        Assert.Single(released, item => item is CpuThermalZones.FinalRelease final && ReferenceEquals(final.Target, underlying));
        Assert.Equal(1, adapter.Moves);
    }

    [Theory]
    [InlineData(0x00040004u, "WBEM_S_TIMEDOUT", ValueStatus.Timeout)]
    [InlineData(0x80041032u, "WBEM_E_CALL_CANCELLED", ValueStatus.Error)]
    [InlineData(0x80041069u, "WBEM_E_TIMED_OUT", ValueStatus.Timeout)]
    [InlineData(0x80041088u, "WBEM_E_PROVIDER_TIMED_OUT", ValueStatus.Timeout)]
    [InlineData(0x800705B4u, "HRESULT_FROM_WIN32(ERROR_TIMEOUT)", ValueStatus.Timeout)]
    [InlineData(0x80041003u, "WBEM_E_ACCESS_DENIED", ValueStatus.Denied)]
    [InlineData(0x80041010u, "WBEM_E_INVALID_CLASS", ValueStatus.Unsupported)]
    [InlineData(0x80041001u, "WBEM_E_FAILED", ValueStatus.Error)]
    [InlineData(0x80043001u, "WBEM_E_RETRY_LATER", ValueStatus.Error)]
    public void Wmi_hresult_is_classified_by_its_documented_meaning(uint code, string definition, ValueStatus expected)
    {
        var (state, zones) = CpuThermalZones.Format(unchecked((int)code), false, [], DateTimeOffset.UtcNow);
        Assert.True(state.Measurement.Status == expected,
            $"{definition} (0x{code:X8}): expected {expected}, got {state.Measurement.Status}");
        Assert.Empty(zones);
    }

    [Fact]
    public void Zero_backward_and_suspend_sized_intervals_do_not_supply_a_baseline()
    {
        Assert.Equal(0, CpuLiveSession.IntervalMs(0, 100));
        Assert.Equal(0, CpuLiveSession.IntervalMs(100, 100));
        Assert.Equal(0, CpuLiveSession.IntervalMs(101, 100));
        Assert.Equal(0, CpuLiveSession.IntervalMs(100, 100 + TimeSpan.FromMinutes(1).Ticks));
        Assert.Equal(2000, CpuLiveSession.IntervalMs(100, 100 + TimeSpan.FromSeconds(2).Ticks));
    }

    [Fact]
    public void Only_pkg_instances_make_the_package_total_after_a_baseline()
    {
        var pkg = PdhReadRuleTests.Power(
            PdhReadRuleTests.Valid("RAPL_Package0_PKG", 40_000),
            PdhReadRuleTests.Valid("RAPL_Package1_pkg", 20_000),
            PdhReadRuleTests.Valid("RAPL_Package1_PP0", 900_000));
        Assert.Equal(60, CpuLiveRules.PackagePower(pkg, 2000).Data);
        Assert.Equal(ValueStatus.NotCollected, CpuLiveRules.PackagePower(pkg, 0).Status);
        var noPkg = PdhReadRuleTests.Power(PdhReadRuleTests.Valid("RAPL_Package1_PP0", 9000));
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.PackagePower(noPkg, 2000).Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveRules.PackagePower(new(PackagePowerState.NoCounter, 0), 0).Status);
    }

    [Fact]
    public void Acpi_read_requires_a_zone_value_and_confirmed_units_and_preserves_access_denial()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(ValueStatus.Denied, CpuThermalZones.Format(unchecked((int)0x80041003), false, [], now).State.Measurement.Status);
        Assert.Equal(ValueStatus.Unsupported, CpuThermalZones.Format(unchecked((int)0x80041010), false, [], now).State.Measurement.Status);
        Assert.Equal("zoneMissing", CpuThermalZones.Format(0, true, [new("TZ00", null), new("TZ01", 0)], now).State.Measurement.Detail);
        Assert.Equal("zoneUnits", CpuThermalZones.Format(0, false, [new("TZ00", 3000)], now).State.Measurement.Detail);
        Assert.True(CpuThermalZones.ConfirmsTenthsKelvin("0.1 K", null));
        Assert.True(CpuThermalZones.ConfirmsTenthsKelvin(null, "Temperature at thermal zone in tenths of degrees Kelvin"));
        Assert.False(CpuThermalZones.ConfirmsTenthsKelvin("Celsius", "tenths of degrees Kelvin"));
        Assert.False(CpuThermalZones.ConfirmsTenthsKelvin(null, null));
        var zones = CpuThermalZones.Format(0, true, [new("TZ00", 3000), new("TZ01", null)], now).Zones;
        Assert.Equal(26.85, zones[0].Measurement.Data, 6);
        Assert.Equal("acpi:zone:TZ00", zones[0].TargetId);
        Assert.Equal(now, zones[0].CollectedUtc);
        Assert.Equal(ValueStatus.Unsupported, zones[1].Measurement.Status);
        Assert.Equal(ValueStatus.Unsupported, CpuLiveSample.NoTemperature.Status);
    }

    [Fact]
    public void Acpi_zone_names_survive_reordering_and_disappearance()
    {
        var now = DateTimeOffset.UtcNow;
        var first = CpuThermalZones.Format(0, true, [new("TZ00", 3000), new("TZ01", 3200)], now);
        var next = CpuThermalZones.Format(0, true, [new("TZ02", 3100), new("TZ01", 3200)], now.AddSeconds(2));
        var zones = CpuThermalZones.WithGoneZones(first.Zones, next.Zones, next.State.CollectedUtc);

        Assert.Equal("acpi:zone:TZ02", zones[0].TargetId);
        Assert.Equal(first.Zones[1].TargetId, zones[1].TargetId);
        Assert.Equal(first.Zones[1].Measurement, zones[1].Measurement);
        Assert.Equal(first.Zones[0].TargetId, zones[2].TargetId);
        Assert.Equal(ValueStatus.Gone, zones[2].Measurement.Status);
        Assert.Equal(next.State.CollectedUtc, zones[2].CollectedUtc);
    }

    [Fact]
    public async Task Real_machine_reports_the_available_counters_from_the_current_token()
    {
        using var session = new CpuLiveSession();
        var utilization = new SystemCpuSampler();
        var first = await Task.Run(() => session.Sample());
        Assert.DoesNotContain(first.Clocks, clock => clock.ClockMhz.Measurement.IsOk);
        Assert.DoesNotContain(first.InstanceClocks, clock => clock.ClockMhz.Measurement.IsOk);
        Assert.False(first.PackagePowerWatts.Measurement.IsOk);
        Assert.Equal(ValueStatus.Unsupported, first.PackageTemperatureC.Measurement.Status);
        Assert.Equal(first.ClockState.CollectedUtc, first.PackageTemperatureC.CollectedUtc);
        utilization.Sample();
        await Task.Delay(CpuLiveSession.Period);
        var next = await Task.Run(() => session.Sample());
        output.WriteLine($"CPU utilization: {Show(utilization.Sample().Total)} %");
        Assert.Empty(next.Clocks);
        var estimates = next.InstanceClocks.Count(clock => clock.ClockMhz.Measurement.IsOk);
        output.WriteLine($"Logical MHz: {Show(next.ClockState.Measurement)}; PDH names: {next.InstanceClocks.Count}, {estimates} estimates, interval {next.ClockState.IntervalMs:F0} ms");
        foreach (var clock in next.InstanceClocks.Take(4))
        {
            output.WriteLine($"{clock.PdhInstance} ({clock.ClockMhz.TargetId}): {Show(clock.ClockMhz.Measurement)}");
        }

        output.WriteLine($"Package power {Show(next.PackagePowerWatts.Measurement)}");
    }

    [Fact]
    public void Unique_values_keep_the_rows_that_appear_once_in_order_and_the_buffers_can_be_reused()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var unique = new Dictionary<string, PdhValue>(StringComparer.OrdinalIgnoreCase);
        CpuLiveRules.UniqueValues([new("0,1", 1, 0), new("0,0", 2, 0), new("x", 3, 0), new("X", 4, 0), new("_Total", 5, 0)], counts, unique);
        Assert.Equal(new[] { "0,1", "0,0", "_Total" }, unique.Keys.ToArray());

        // The previous sample's rows must not survive into the next one.
        CpuLiveRules.UniqueValues([new("0,2", 6, 0)], counts, unique);
        Assert.Equal(new[] { "0,2" }, unique.Keys.ToArray());
        Assert.Equal(new[] { "0,1", "0,0", "_Total" }, CpuLiveRules.UniqueValues(
            [new("0,1", 1, 0), new("0,0", 2, 0), new("x", 3, 0), new("X", 4, 0), new("_Total", 5, 0)]).Keys.ToArray());
    }

    [Fact]
    public void A_published_sample_does_not_change_when_the_session_reads_the_next_one()
    {
        var calls = 0;
        var query = new SteppingPdhQuery();
        using var session = new CpuLiveSession(() => query, (nint counter, uint format, ref uint size, out uint count, nint buffer) =>
        {
            count = 0;
            if (counter != 1)
            {
                size = 0;
                return Pdh.Success;
            }

            var step = Volatile.Read(ref calls);
            (string Name, double Value)[] rows = [("0,0", 100 + step), ("0,2", 1), ("0,1", 200 + step), ("0,2", 2), ("_Total", 150 + step)];
            var names = (int)(rows.Length * PdhArray.ItemSize);
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var item = (int)(index * PdhArray.ItemSize);
                System.Runtime.InteropServices.Marshal.WriteIntPtr(buffer, item, buffer + names);
                System.Runtime.InteropServices.Marshal.WriteInt32(buffer, item + 8, 0);
                System.Runtime.InteropServices.Marshal.WriteInt64(buffer, item + 16, BitConverter.DoubleToInt64Bits(row.Value));
                var text = row.Name + "\0";
                System.Runtime.InteropServices.Marshal.Copy(text.ToCharArray(), 0, buffer + names, text.Length);
                names += text.Length * sizeof(char);
            }

            size = (uint)names;
            count = (uint)rows.Length;
            return Pdh.Success;
        });

        Interlocked.Increment(ref calls);
        _ = session.Sample(); // the first sample has no baseline
        Interlocked.Increment(ref calls);
        var first = session.Sample();
        Interlocked.Increment(ref calls);
        var second = session.Sample();

        // Duplicated names are dropped, the total row is not an instance, and the order is the order of the rows.
        Assert.Equal(new[] { "0,0", "0,1" }, first.InstanceClocks.Select(item => item.PdhInstance).ToArray());
        Assert.Equal(new[] { "0,0", "0,1" }, second.InstanceClocks.Select(item => item.PdhInstance).ToArray());
        // The first sample still holds its own values after the buffers were rewritten for the second.
        Assert.Equal(new[] { 102.0, 202.0 }, first.InstanceClocks.Select(item => item.PerformancePercent.Measurement.Data).ToArray());
        Assert.Equal(new[] { 103.0, 203.0 }, second.InstanceClocks.Select(item => item.PerformancePercent.Measurement.Data).ToArray());
        Assert.NotSame(first.InstanceClocks, second.InstanceClocks);
        Assert.NotSame(first.InstanceClocks[0], second.InstanceClocks[0]);
        // What does not change between samples is created once.
        Assert.Same(first.InstanceClocks[0].PdhInstance, second.InstanceClocks[0].PdhInstance);
        Assert.Same(first.InstanceClocks[0].PerformancePercent.TargetId, second.InstanceClocks[0].PerformancePercent.TargetId);
        Assert.Equal("pdh:processor:0,1", second.InstanceClocks[1].PerformancePercent.TargetId);
    }

    private sealed class SteppingPdhQuery : ITimedPdhQuery
    {
        private static readonly long Start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
        private int _adds;
        private int _collects;
        public bool IsOpen => true;
        public uint OpenStatus => 0;

        public nint Add(string englishPath, out uint status)
        {
            status = 0;
            return ++_adds;
        }

        public uint Collect(out long localFileTime)
        {
            localFileTime = Start + _collects * TimeSpan.TicksPerSecond * 2;
            return Collect();
        }

        public uint Collect()
        {
            _collects++;
            return 0;
        }

        public void Dispose()
        {
        }
    }

    private static string Show(Value<double> value) => value.IsOk ? $"{value.Data:F2} ({value.Source})" : $"{value.Status}: {value.Detail}";
    private static Dictionary<string, PdhValue> Rows(params PdhValue[] rows) => CpuLiveRules.UniqueValues(rows);

    private sealed class BlockingPdhQuery(int blockedAdd, ManualResetEventSlim entered, ManualResetEventSlim release) : ITimedPdhQuery
    {
        public bool IsOpen => true;
        public uint OpenStatus => 0;
        public int Adds { get; private set; }
        public int Collects { get; private set; }
        public bool Disposed { get; private set; }

        public nint Add(string englishPath, out uint status)
        {
            if (++Adds == blockedAdd)
            {
                entered.Set();
                Assert.True(release.Wait(Pulse.SafetyNet));
            }

            status = 0;
            return Adds;
        }

        public uint Collect(out long localFileTime)
        {
            localFileTime = DateTimeOffset.UtcNow.ToFileTime();
            return Collect();
        }

        public uint Collect()
        {
            Collects++;
            return 0xC0000BB9; // Do not hand fixture handles to the native array reader.
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class BlockingWmiLocator(WmiService service, ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        public WmiService ConnectServer(string server, string scope)
        {
            entered.Set();
            Assert.True(release.Wait(Pulse.SafetyNet));
            return service;
        }
    }

    private sealed class WmiService
    {
        public int Queries { get; private set; }

        public object[] ExecQuery(string query, string dialect, int flags)
        {
            Queries++;
            return [];
        }
    }

    private sealed class EnumeratingLocator(EnumeratingService service)
    {
        public EnumeratingService ConnectServer(string server, string scope) => service;
    }

    private sealed class EnumeratingService(System.Collections.IEnumerator enumerator)
    {
        public System.Collections.IEnumerable ExecQuery(string query, string dialect, int flags) => new Items(enumerator);

        private sealed class Items(System.Collections.IEnumerator enumerator) : System.Collections.IEnumerable
        {
            public System.Collections.IEnumerator GetEnumerator() => enumerator;
        }
    }

    // Like the framework's COM enumerator view: a managed enumerator that wraps the native one.
    private sealed class AdapterEnumerator(object underlying, CancellationTokenSource stop)
        : System.Collections.IEnumerator, System.Runtime.InteropServices.ICustomAdapter
    {
        public int Moves { get; private set; }

        public object Current => new object();

        public bool MoveNext()
        {
            Moves++;
            stop.Cancel();
            return true;
        }

        public void Reset() => throw new NotSupportedException();

        public object GetUnderlyingObject() => underlying;
    }
}

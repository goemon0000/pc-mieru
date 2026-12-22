using System.Collections;
using System.Runtime.InteropServices;
using PcMieru.Core;
using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public partial class DataAndPagesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_WMI_zone_temperatures_allow_the_next_query(bool allMissing)
    {
        const string classUnavailable = "WMI thermal zone class unavailable";
        const string missing = "no thermal zone readings exposed";
        var queries = 0;
        var wmi = new NativeWmi(call =>
        {
            if (call == "WMI query")
            {
                Interlocked.Increment(ref queries);
            }
        }, twoZones: true, firstTemperatureMissing: allMissing);
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var clock = new CpuSamplingClock();
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () => new LiveSessionFixture(),
            };
            (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones)? point = null;
            using var panel = new CpuLivePanel(context, 8, (token, read) =>
            {
                var result = CpuThermalZones.Read(token, wmi.Open, _ => { }, read);
                point = result;
                return result;
            }, manualSampling: true);
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            try
            {
                panel.SetSampling(true);
                Assert.True(Ui.PumpUntil(() => panel.RowsText.Contains(missing, StringComparison.Ordinal)
                    || panel.RowsText.Contains(classUnavailable, StringComparison.Ordinal)), panel.RowsText);
                Assert.DoesNotContain(classUnavailable, panel.RowsText, StringComparison.Ordinal);
                Assert.True(point.HasValue);
                var (state, zones) = point.Value;
                Assert.Equal(allMissing ? ValueStatus.Unsupported : ValueStatus.Ok, state.Measurement.Status);
                if (allMissing)
                {
                    Assert.Equal("zoneMissing", state.Measurement.Detail);
                }
                else
                {
                    Assert.Contains("26.9", panel.RowsText, StringComparison.Ordinal);
                }
                Assert.Collection(zones,
                    first => Assert.Equal(allMissing ? ValueStatus.Unsupported : ValueStatus.Ok, first.Measurement.Status),
                    second =>
                    {
                        Assert.Equal(CpuThermalZones.TargetPrefix + "TZ01", second.TargetId);
                        Assert.Equal(ValueStatus.Unsupported, second.Measurement.Status);
                        Assert.Equal("zoneMissing", second.Measurement.Detail);
                    });
                Assert.Equal(1, Volatile.Read(ref queries));
                clock.Advance(panel, (int)CpuLiveSession.Period.TotalMilliseconds);
                Assert.True(Ui.PumpUntil(() => Volatile.Read(ref queries) == 2));
            }
            finally
            {
                panel.SetSampling(false);
                Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            }
        });
    }

    [Fact]
    public void Invalid_WMI_class_during_enumeration_marks_the_class_unavailable()
    {
        var wmi = new NativeWmi(call =>
        {
            if (call == "WMI results MoveNext")
            {
                throw new COMException(null, unchecked((int)0x80041010));
            }
        });
        var point = CpuThermalZones.Read(CancellationToken.None, wmi.Open, _ => { });
        Assert.Equal(ValueStatus.Unsupported, point.State.Measurement.Status);
        Assert.Equal("zoneClassMissing", point.State.Measurement.Detail);
        Assert.Empty(point.Zones);
    }

    [Theory]
    [InlineData(0x80041003u, ValueStatus.Denied)]
    [InlineData(0x80070005u, ValueStatus.Denied)]
    [InlineData(0x80041010u, ValueStatus.Error)]
    public void WMI_temperature_denials_and_errors_affect_only_the_failed_zone(uint hresult, ValueStatus status)
    {
        var wmi = new NativeWmi(_ => { }, twoZones: true, secondTemperatureHResult: hresult);
        var point = CpuThermalZones.Read(CancellationToken.None, wmi.Open, _ => { });
        Assert.Equal(ValueStatus.Ok, point.State.Measurement.Status);
        Assert.Collection(point.Zones,
            first => Assert.Equal(ValueStatus.Ok, first.Measurement.Status),
            second => Assert.Equal(status, second.Measurement.Status));
    }

    private static void Interrupted_collect_advances_pdh_baseline(int offsetFromDeadline)
    {
        using var stop = new CancellationTokenSource();
        var epoch = DateTimeOffset.UnixEpoch;
        long now = 100;
        var read = new CpuLiveRead(() => now);
        var times = new Queue<int>([100, 2000, 4101]);
        var arrays = 0;
        var pdh = new NativePdh(name =>
        {
            if (name == "PDH collect" && times.Count == 1)
            {
                now = 4000 + offsetFromDeadline;
                if (offsetFromDeadline <= 0)
                {
                    stop.Cancel();
                }
            }
        }, moreData: false, collectTime: () => epoch.AddMilliseconds(times.Dequeue()).ToFileTime());

        using var session = new CpuLiveSession(pdh.Open, ReadArray);
        var first = session.Sample(CancellationToken.None, read);
        Assert.Equal(ValueStatus.NotCollected, first.PackagePowerWatts.Measurement.Status);
        Assert.Equal(2, arrays);
        now = 2000;
        if (offsetFromDeadline <= 0)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => session.Sample(stop.Token, read));
            Assert.False(read.Expired);
        }
        else
        {
            Assert.Throws<TimeoutException>(() => session.Sample(stop.Token, read));
        }
        Assert.Equal(2, arrays);

        now = 4101;
        read.Reset();
        var next = session.Sample(CancellationToken.None, read);
        Assert.Equal(2101.0, next.PackagePowerWatts.IntervalMs);
        Assert.Equal(55.0, next.PackagePowerWatts.Measurement.Data);
        var cpu = Assert.Single(next.InstanceClocks);
        Assert.Equal(2101.0, cpu.PerformancePercent.IntervalMs);
        Assert.Equal(130.0, cpu.PerformancePercent.Measurement.Data);
        Assert.Equal(4, arrays);

        uint ReadArray(nint counter, uint format, ref uint size, out uint count, nint buffer)
        {
            arrays++;
            var name = counter == 1 ? "0,0\0" : "RAPL_Package0_PKG\0";
            Marshal.WriteIntPtr(buffer, buffer + PdhArray.ItemSize);
            Marshal.WriteInt32(buffer, 8, 0);
            Marshal.WriteInt64(buffer, 16, BitConverter.DoubleToInt64Bits(counter == 1 ? 130 : 55_000));
            Marshal.Copy(name.ToCharArray(), 0, buffer + PdhArray.ItemSize, name.Length);
            size = (uint)(PdhArray.ItemSize + name.Length * sizeof(char));
            count = 1;
            return Pdh.Success;
        }
    }

    private static void Old_read_completion_preserves_new_wait_deadline(
        int offsetFromDeadline, bool holdCleanup, bool laterNativeDeadline = false,
        int slotReleaseDelay = 0, int observationDelay = 0)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var entered = new CountdownEvent(2);
            using var closing = new CountdownEvent(2);
            using var returnFromRead = new ManualResetEventSlim();
            using var finishCleanup = new ManualResetEventSlim(!holdCleanup && slotReleaseDelay == 0);
            using var finishNewRead = new ManualResetEventSlim();
            using var reserved = new CountdownEvent(2);
            using var startNativeRead = new ManualResetEventSlim(!laterNativeDeadline);
            var clock = new CpuSamplingClock();
            var pdhOpens = 0;
            var wmiReads = 0;
            void BlockOld(string name)
            {
                Assert.True(name is "PDH open" or "WMI locator", name);
                entered.Signal();
                Assert.True(returnFromRead.Wait(TimeSpan.FromSeconds(10)));
            }

            void Cleanup()
            {
                closing.Signal();
                Assert.True(finishCleanup.Wait(TimeSpan.FromSeconds(10)));
            }

            var pdh = new NativePdh(BlockOld, moreData: false, dispose: Cleanup);
            var wmi = new NativeWmi(BlockOld);
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () =>
                {
                    if (Interlocked.Increment(ref pdhOpens) != 1)
                    {
                        return new LiveSessionFixture(_ =>
                        {
                            Assert.True(finishNewRead.Wait(TimeSpan.FromSeconds(10)));
                            return LivePoint(first: false);
                        });
                    }

                    AwaitNativeStart();
                    return new CpuLiveSession(pdh.Open, pdh.ReadArray);
                },
            };
            using var oldPanel = new CpuLivePanel(context, 8, ReadThermal, manualSampling: true);
            // Keep the old owner live in this case so it can publish a native deadline after
            // the new generation has started waiting for its reserved slot.
            using var waitingPanel = laterNativeDeadline ? new CpuLivePanel(context, 8, ReadThermal, manualSampling: true) : null;
            var panel = waitingPanel ?? oldPanel;
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            try
            {
                oldPanel.SetSampling(true);
                Assert.True(reserved.Wait(TimeSpan.FromSeconds(5)));
                if (!laterNativeDeadline)
                {
                    Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
                    oldPanel.SetSampling(false);
                }

                clock.Advance(null, 1000);
                panel.SetSampling(true);
                AssertRows("Not collected");

                if (laterNativeDeadline)
                {
                    clock.Advance(null, 100);
                    startNativeRead.Set();
                    Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
                    oldPanel.SetSampling(false);
                    clock.Advance(panel, 1900);
                    AssertRows("Not collected");
                    clock.Advance(null, 100 + offsetFromDeadline);
                }
                else
                {
                    if (slotReleaseDelay != 0)
                    {
                        // The next retry is due at 2050 ms. A released slot is usable at the 2001 ms check.
                        clock.Advance(panel, 1950);
                        AssertRows("Not collected");
                        clock.Advance(null, 50 + offsetFromDeadline);
                    }
                    else
                    {
                        clock.Advance(null, 2000 + offsetFromDeadline);
                    }
                }

                returnFromRead.Set();
                Assert.True(closing.Wait(TimeSpan.FromSeconds(5)));
                if (slotReleaseDelay != 0)
                {
                    clock.Advance(null, slotReleaseDelay);
                    finishCleanup.Set();
                }
                if (!holdCleanup)
                {
                    Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
                }

                clock.Advance(panel, observationDelay);
                AssertRows(offsetFromDeadline + slotReleaseDelay <= 0 ? "Not collected" : "Timed out");
                if (holdCleanup)
                {
                    Assert.Equal(1, Volatile.Read(ref pdhOpens));
                    Assert.Equal(1, Volatile.Read(ref wmiReads));
                    finishCleanup.Set();
                    Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
                    clock.Advance(panel, 100);
                    AssertRows("Timed out");
                }

                finishNewRead.Set();
                Assert.True(Ui.PumpUntil(() => panel.RowsText.Contains("55 W", StringComparison.Ordinal)
                    && panel.RowsText.Contains("26.9", StringComparison.Ordinal)), panel.RowsText);
            }
            finally
            {
                panel.SetSampling(false);
                oldPanel.SetSampling(false);
                startNativeRead.Set();
                returnFromRead.Set();
                finishCleanup.Set();
                finishNewRead.Set();
                Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            }

            void AssertRows(string expected) => Assert.All(panel.RowsText.Split(Environment.NewLine).Take(2),
                row => Assert.Contains(expected, row, StringComparison.Ordinal));

            void AwaitNativeStart()
            {
                reserved.Signal();
                Assert.True(startNativeRead.Wait(TimeSpan.FromSeconds(10)));
            }

            (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) ReadThermal(CancellationToken token, CpuLiveRead read)
            {
                if (Interlocked.Increment(ref wmiReads) == 1)
                {
                    AwaitNativeStart();
                    return CpuThermalZones.Read(token, wmi.Open, obj =>
                    {
                        if (ReferenceEquals(obj, wmi))
                        {
                            Cleanup();
                        }
                    }, read);
                }

                return CpuLiveRead.Call(read, token, () =>
                {
                    Assert.True(finishNewRead.Wait(TimeSpan.FromSeconds(10)));
                    return CpuThermalZones.Format(0, true, [new("TZ00", 3000)], DateTimeOffset.UtcNow);
                });
            }
        });
    }

    private static void Suspend_and_resume_while_native_reads_are_blocked()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var entered = new CountdownEvent(2);
            using var release = new ManualResetEventSlim();
            var clock = new CpuSamplingClock();
            var pdhOpens = 0;
            var wmiReads = 0;
            var old = new LiveSessionFixture(_ =>
            {
                BlockOldRead();
                return LivePoint(first: false, watts: 987);
            });
            var resumed = new LiveSessionFixture();
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () => Interlocked.Increment(ref pdhOpens) == 1 ? old : resumed,
                CpuThermalReader = _ =>
                {
                    var first = Interlocked.Increment(ref wmiReads) == 1;
                    if (first)
                    {
                        BlockOldRead();
                    }
                    return CpuThermalZones.Format(0, true, [new("TZ00", first ? 3000u : 3100u)], DateTimeOffset.UtcNow);
                },
            };
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            using var form = new MainForm(context);
            try
            {
                form.Show();
                context.Navigate("performance", argument: "cpu");
                var page = Assert.IsType<PerformancePage>(form.CurrentPage);
                Assert.True(Ui.PumpUntil(() => entered.IsSet));
                var panel = Assert.IsType<CpuLivePanel>(page.CpuLive);
                var activeTimers = CpuLivePanel.ActiveSamplingTimers;
                BroadcastCpuPower(form, 0x0004);
                Assert.Equal(activeTimers - 1, CpuLivePanel.ActiveSamplingTimers);
                var redraws = 0;
                var rowsLabel = Assert.Single(panel.Controls.Find("cpuLiveRows", false));
                EventHandler countRedraw = (_, _) => redraws++;
                rowsLabel.TextChanged += countRedraw;
                clock.Advance(panel, 10_000);
                Ui.Settle(() => panel.RowsText);
                Assert.Equal(1, Volatile.Read(ref pdhOpens));
                Assert.Equal(1, Volatile.Read(ref wmiReads));
                Assert.Equal(0, redraws);
                rowsLabel.TextChanged -= countRedraw;

                BroadcastCpuPower(form, 0x0012);
                Assert.Same(panel, page.CpuLive);
                Assert.Equal(activeTimers, CpuLivePanel.ActiveSamplingTimers);
                var displayed = new List<string> { panel.RowsText };
                rowsLabel.TextChanged += (_, _) => displayed.Add(panel.RowsText);
                AssertRows("Not collected");
                clock.Advance(panel, 2000);
                AssertRows("Not collected");
                clock.Advance(panel, 1);
                AssertRows("Timed out");
                Assert.Equal(0, resumed.Reads);
                Assert.Equal(1, Volatile.Read(ref wmiReads));

                // Not "wait until no worker runs": the two old reads end one after the other, and the retry timer of the resumed run may take the first
                // free slot before the second one is free. The resumed run then never has a moment without a worker (seen on a busy PC, a 20 s hang).
                release.Set();
                Assert.True(Ui.PumpUntil(() => old.Disposed), "the old session was not closed");
                clock.Advance(panel, 100);
                Assert.True(Ui.PumpUntil(() => panel.RowsText.Contains("36.9", StringComparison.Ordinal)
                    && panel.RowsText.Split(Environment.NewLine)[0].Contains("Not collected", StringComparison.Ordinal)),
                    panel.RowsText);
                clock.Advance(panel, 2000);
                Assert.True(Ui.PumpUntil(() => panel.RowsText.Contains("55 W", StringComparison.Ordinal)));
                Assert.Equal(2, resumed.Reads);
                Assert.DoesNotContain(displayed, rows => rows.Contains("987 W", StringComparison.Ordinal)
                    || rows.Contains("26.9", StringComparison.Ordinal));

                void AssertRows(string status) => Assert.All(panel.RowsText.Split(Environment.NewLine).Take(2),
                    row => Assert.Contains(status, row, StringComparison.Ordinal));
            }
            finally
            {
                form.Dispose();
                release.Set();
                Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            }

            void BlockOldRead()
            {
                entered.Signal();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            }
        });
    }

    private static void Stopping_between_native_calls_releases_resources(string boundary)
    {
        using var stop = new CancellationTokenSource();
        var calls = new List<string>();
        var releases = new List<object>();
        void Observe(string name)
        {
            calls.Add(name);
            if (name == boundary)
            {
                stop.Cancel();
            }
        }

        if (boundary.StartsWith("PDH", StringComparison.Ordinal))
        {
            var pdh = new NativePdh(Observe, boundary == "PDH_MORE_DATA after stop");
            using (var session = new CpuLiveSession(pdh.Open, pdh.ReadArray))
            {
                Assert.ThrowsAny<OperationCanceledException>(() => session.Sample(stop.Token));
            }
            Assert.True(pdh.Disposed);
        }
        else
        {
            var wmi = new NativeWmi(Observe);
            Assert.ThrowsAny<OperationCanceledException>(() => CpuThermalZones.Read(stop.Token, wmi.Open, value =>
            {
                if (value is not null)
                {
                    releases.Add(value);
                }
            }));
            Assert.Contains(wmi, releases);
            if (calls.Contains("WMI results Current"))
            {
                Assert.Contains(wmi.Zone, releases);
            }
            if (calls.Contains("WMI schema"))
            {
                Assert.Contains(wmi.Schema, releases);
            }
        }

        Assert.Equal(boundary, calls.Last());
        Assert.Single(calls, name => name == boundary);
    }

    private static void Each_native_call_gets_its_own_deadline()
    {
        long now = 10_000;
        var read = new CpuLiveRead(() => now);
        void Advance(string _)
        {
            Assert.Equal(now + 2000, read.ActiveDeadline);
            now += 1999;
        }

        var pdh = new NativePdh(Advance, moreData: true);
        using (var session = new CpuLiveSession(pdh.Open, pdh.ReadArray))
        {
            _ = session.Sample(CancellationToken.None, read);
        }
        Assert.False(read.Expired);
        Assert.Null(read.ActiveDeadline);

        var wmi = new NativeWmi(Advance);
        var point = CpuThermalZones.Read(CancellationToken.None, wmi.Open, _ =>
        {
            Assert.Null(read.ActiveDeadline);
            now += 5000;
        }, read);
        Assert.True(point.State.Measurement.IsOk);
        Assert.False(read.Expired);
        Assert.Null(read.ActiveDeadline);
    }

    private static void Late_native_returns_expire_the_current_generation_during_cleanup()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            var clock = new CpuSamplingClock();
            using var entered = new CountdownEvent(2);
            using var closing = new CountdownEvent(2);
            using var returnFromRead = new ManualResetEventSlim();
            using var finishCleanup = new ManualResetEventSlim();
            void Read(string name)
            {
                Assert.True(name is "PDH open" or "WMI locator", name);
                entered.Signal();
                Assert.True(returnFromRead.Wait(TimeSpan.FromSeconds(10)));
            }

            void Cleanup()
            {
                closing.Signal();
                Assert.True(finishCleanup.Wait(TimeSpan.FromSeconds(10)));
            }

            var pdh = new NativePdh(Read, moreData: false, dispose: Cleanup);
            var wmi = new NativeWmi(Read);
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = clock.Read,
                CpuLiveSessionFactory = () => new CpuLiveSession(pdh.Open, pdh.ReadArray),
            };
            using var panel = new CpuLivePanel(context, 8, (token, read) =>
                CpuThermalZones.Read(token, wmi.Open, obj =>
                {
                    if (ReferenceEquals(obj, wmi))
                    {
                        Cleanup();
                    }
                }, read), manualSampling: true);
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            try
            {
                panel.SetSampling(true);
                Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
                clock.Advance(null, 2001);
                returnFromRead.Set();
                Assert.True(closing.Wait(TimeSpan.FromSeconds(5)));
                panel.RefreshSampling();
                Assert.All(panel.RowsText.Split(Environment.NewLine).Take(2),
                    row => Assert.Contains("Timed out", row, StringComparison.Ordinal));
            }
            finally
            {
                panel.SetSampling(false);
                returnFromRead.Set();
                finishCleanup.Set();
                Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            }
        });
    }

    private sealed class NativePdh(Action<string> observe, bool moreData, Action? dispose = null,
        Func<long>? collectTime = null) : ITimedPdhQuery
    {
        private int _adds;
        private bool _retry = moreData;
        public bool Disposed { get; private set; }
        public bool IsOpen => true;
        public uint OpenStatus => Pdh.Success;

        public ITimedPdhQuery Open()
        {
            observe("PDH open");
            return this;
        }

        public nint Add(string englishPath, out uint status)
        {
            observe(++_adds == 1 ? "PDH performance add" : "PDH power add");
            status = Pdh.Success;
            return _adds;
        }

        public uint Collect(out long localFileTime)
        {
            localFileTime = collectTime?.Invoke() ?? DateTimeOffset.UtcNow.ToFileTime();
            return Collect();
        }

        public uint Collect()
        {
            observe("PDH collect");
            return Pdh.Success;
        }

        public uint ReadArray(nint counter, uint format, ref uint size, out uint count, nint buffer)
        {
            count = 0;
            if (_retry)
            {
                _retry = false;
                size = 100_000;
                observe("PDH_MORE_DATA after stop");
                return Pdh.MoreData;
            }

            observe(counter == 1 ? "PDH performance array" : "PDH power array");
            return Pdh.Success;
        }

        public void Dispose()
        {
            Disposed = true;
            dispose?.Invoke();
        }
    }

    private sealed class NativeWmi(Action<string> observe, bool twoZones = false, bool firstTemperatureMissing = false,
        uint secondTemperatureHResult = 0x80041002)
    {
        public NativeWmiObject Zone { get; } = new(observe, schema: false,
            temperatureHResult: firstTemperatureMissing ? 0x80041002u : 0u);
        private readonly NativeWmiObject _secondZone = new(observe, schema: false, "TZ01", secondTemperatureHResult);
        public NativeWmiObject Schema { get; } = new(observe, schema: true);

        public NativeWmi Open()
        {
            observe("WMI locator");
            return this;
        }

        public NativeWmi ConnectServer(string server, string scope)
        {
            observe("WMI connect");
            return this;
        }

        public IEnumerable ExecQuery(string query, string dialect, int flags)
        {
            observe("WMI query");
            return new NativeWmiItems(observe, "results", twoZones ? [Zone, _secondZone] : [Zone]);
        }

        public NativeWmiObject Get(string name, int flags)
        {
            observe("WMI schema");
            return Schema;
        }
    }

    private sealed class NativeWmiItems(Action<string> observe, string name, params object[] items) : IEnumerable
    {
        public IEnumerator GetEnumerator()
        {
            observe($"WMI {name} enumerator");
            return new Enumerator(observe, name, items);
        }

        private sealed class Enumerator(Action<string> observe, string name, object[] items) : IEnumerator
        {
            private int _index = -1;
            public object Current
            {
                get
                {
                    observe($"WMI {name} Current");
                    return items[_index];
                }
            }

            public bool MoveNext()
            {
                observe($"WMI {name} MoveNext");
                return ++_index < items.Length;
            }

            public void Reset() => throw new NotSupportedException();
        }
    }

    private sealed class NativeWmiObject(Action<string> observe, bool schema, string instance = "TZ00",
        uint temperatureHResult = 0)
    {
        public NativeWmiObject Properties_
        {
            get
            {
                observe(schema ? "WMI schema properties" : "WMI instance properties");
                return this;
            }
        }

        public NativeWmiProperty Item(string name)
        {
            var property = schema ? "schema" : name == "InstanceName" ? "instance name" : "temperature";
            observe($"WMI {property} item");
            return new NativeWmiProperty(observe, property, instance, temperatureHResult);
        }
    }

    private sealed class NativeWmiProperty(Action<string> observe, string property, string instance, uint temperatureHResult)
    {
        public object Value
        {
            get
            {
                observe($"WMI {property} value");
                if (property == "temperature" && temperatureHResult != 0)
                {
                    throw new COMException(null, unchecked((int)temperatureHResult));
                }
                return property == "instance name" ? instance : 3000u;
            }
        }

        public int CIMType
        {
            get
            {
                observe("WMI CIM type");
                return 19;
            }
        }

        public IEnumerable Qualifiers_
        {
            get
            {
                observe("WMI qualifiers");
                return new NativeWmiItems(observe, "qualifiers", new NativeWmiQualifier(observe));
            }
        }
    }

    private sealed class NativeWmiQualifier(Action<string> observe)
    {
        public string Name
        {
            get
            {
                observe("WMI qualifier name");
                return "Units";
            }
        }

        public string Value
        {
            get
            {
                observe("WMI qualifier value");
                return "0.1 K";
            }
        }
    }
}

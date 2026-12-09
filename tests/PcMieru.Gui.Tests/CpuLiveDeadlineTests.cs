using System.Runtime.InteropServices;
using PcMieru.Core;
using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public partial class DataAndPagesTests
{
    [Theory]
    [InlineData("normal second read")]
    [InlineData("returns before deadline")]
    [InlineData("returns after deadline")]
    [InlineData("returns late between timer ticks")]
    [InlineData("returns late with cleanup pending")]
    [InlineData("does not return")]
    [InlineData("delayed after unsupported")]
    [InlineData("delayed after denied")]
    [InlineData("delayed after error")]
    [InlineData("reopen during cleanup")]
    [InlineData("reopen before old deadline")]
    [InlineData("reopen after old deadline")]
    [InlineData("reopen and old read returns within deadline")]
    [InlineData("PDH_MORE_DATA after stop")]
    [InlineData("PDH open")]
    [InlineData("PDH performance add")]
    [InlineData("PDH power add")]
    [InlineData("PDH collect")]
    [InlineData("PDH performance array")]
    [InlineData("PDH power array")]
    [InlineData("WMI locator")]
    [InlineData("WMI connect")]
    [InlineData("WMI query")]
    [InlineData("WMI results enumerator")]
    [InlineData("WMI results MoveNext")]
    [InlineData("WMI results Current")]
    [InlineData("WMI instance properties")]
    [InlineData("WMI instance name item")]
    [InlineData("WMI instance name value")]
    [InlineData("WMI temperature item")]
    [InlineData("WMI temperature value")]
    [InlineData("WMI schema")]
    [InlineData("WMI schema properties")]
    [InlineData("WMI schema item")]
    [InlineData("WMI CIM type")]
    [InlineData("WMI qualifiers")]
    [InlineData("WMI qualifiers enumerator")]
    [InlineData("WMI qualifiers MoveNext")]
    [InlineData("WMI qualifiers Current")]
    [InlineData("WMI qualifier name")]
    [InlineData("WMI qualifier value")]
    [InlineData("staggered native calls")]
    [InlineData("WMI cancellation before deadline")]
    [InlineData("WMI cancellation after deadline")]
    [InlineData("collect succeeds just before deadline (PDH only)")]
    [InlineData("collect succeeds at deadline (PDH only)")]
    [InlineData("collect succeeds just after deadline (PDH only)")]
    [InlineData("old read returns just before new wait deadline")]
    [InlineData("old read returns just after new wait deadline")]
    [InlineData("old slot clears just after new wait deadline")]
    [InlineData("old native deadline is later than new wait deadline")]
    [InlineData("suspend and resume while native reads are blocked")]
    public void Cpu_live_read_deadline_table(string scenario)
    {
        switch (scenario)
        {
            case "collect succeeds just before deadline (PDH only)":
                Interrupted_collect_advances_pdh_baseline(-1);
                return;
            case "collect succeeds at deadline (PDH only)":
                Interrupted_collect_advances_pdh_baseline(0);
                return;
            case "collect succeeds just after deadline (PDH only)":
                Interrupted_collect_advances_pdh_baseline(1);
                return;
            case "old read returns just before new wait deadline":
                Old_read_completion_preserves_new_wait_deadline(-1, holdCleanup: false);
                return;
            case "old read returns just after new wait deadline":
                Old_read_completion_preserves_new_wait_deadline(1, holdCleanup: true);
                return;
            case "old slot clears just after new wait deadline":
                Old_read_completion_preserves_new_wait_deadline(1, holdCleanup: false);
                return;
            case "old native deadline is later than new wait deadline":
                Old_read_completion_preserves_new_wait_deadline(1, holdCleanup: true, laterNativeDeadline: true);
                return;
            case "suspend and resume while native reads are blocked":
                Suspend_and_resume_while_native_reads_are_blocked();
                return;
        }

        if (scenario == "staggered native calls")
        {
            Each_native_call_gets_its_own_deadline();
            return;
        }

        if (scenario == "returns late with cleanup pending")
        {
            Late_native_returns_expire_the_current_generation_during_cleanup();
            return;
        }

        if (scenario.StartsWith("PDH", StringComparison.Ordinal)
            || (scenario.StartsWith("WMI", StringComparison.Ordinal) && !scenario.StartsWith("WMI cancellation", StringComparison.Ordinal)))
        {
            Stopping_between_native_calls_releases_resources(scenario);
            return;
        }

        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var release = new ManualResetEventSlim();
            using var close = new ManualResetEventSlim();
            using var closing = new ManualResetEventSlim();
            using var wmiClosing = new ManualResetEventSlim();
            var epoch = DateTimeOffset.UtcNow;
            long now = 10_000;
            long ReadClock() => Volatile.Read(ref now);
            DateTimeOffset Utc() => epoch.AddMilliseconds(ReadClock());
            var pdhCalls = 0;
            var wmiCalls = 0;
            var wmiStatus = -1;
            var closes = 0;
            var reopen = scenario.StartsWith("reopen", StringComparison.Ordinal);
            var cleanup = scenario == "reopen during cleanup";
            var wmiCancellation = scenario.StartsWith("WMI cancellation", StringComparison.Ordinal);
            var waitOn = reopen && !cleanup || wmiCancellation ? 1 : 2;
            var firstStatus = scenario switch
            {
                "delayed after unsupported" => ValueStatus.Unsupported,
                "delayed after denied" => ValueStatus.Denied,
                "delayed after error" => ValueStatus.Error,
                _ => ValueStatus.Ok,
            };
            var context = new GuiContext(services, pump, theme, new GuiSettings())
            {
                CpuLiveClock = ReadClock,
                CpuLiveSessionFactory = () => new LiveSessionFixture(_ =>
                {
                    var call = Interlocked.Increment(ref pdhCalls);
                    WaitForRelease(call);
                    var sample = LivePoint(first: false, watts: 54 + call);
                    return sample with
                    {
                        ClockState = sample.ClockState with { CollectedUtc = Utc() },
                        PackagePowerWatts = sample.PackagePowerWatts with
                        {
                            Measurement = call == 1 && firstStatus != ValueStatus.Ok
                                ? Value.Missing<double>(firstStatus, "PDH") : sample.PackagePowerWatts.Measurement,
                        },
                    };
                }, () =>
                {
                    if (cleanup && Interlocked.Increment(ref closes) == 1)
                    {
                        closing.Set();
                        close.Wait(TimeSpan.FromSeconds(10));
                    }
                }),
            };
            using var panel = new CpuLivePanel(context, 8, ReadThermal, manualSampling: true);
            Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            var displayed = new List<string>();
            Assert.Single(panel.Controls.Find("cpuLiveRows", false)).TextChanged += (_, _) => displayed.Add(panel.RowsText);
            try
            {
                panel.SetSampling(true);
                if (wmiCancellation)
                {
                    WaitForCalls(1);
                    if (scenario == "WMI cancellation after deadline")
                    {
                        Advance(2000);
                        AssertRows("Timed out", "Timed out");
                        release.Set();
                        Assert.True(Ui.PumpUntil(() => Volatile.Read(ref wmiStatus) != -1));
                        Assert.Equal(ValueStatus.Timeout, (ValueStatus)Volatile.Read(ref wmiStatus));
                    }
                    else
                    {
                        release.Set();
                        Assert.True(Ui.PumpUntil(() => Row(1).Contains(StatusText(ValueStatus.Error), StringComparison.Ordinal)), panel.RowsText);
                    }
                    return;
                }

                if (reopen)
                {
                    WaitForCalls(1);
                    if (cleanup)
                    {
                        Assert.True(Ui.PumpUntil(() => Row(0).Contains("55 W", StringComparison.Ordinal)));
                    }

                    panel.SetSampling(false);
                    if (cleanup)
                    {
                        Assert.True(closing.Wait(TimeSpan.FromSeconds(5)));
                        Assert.True(wmiClosing.Wait(TimeSpan.FromSeconds(5)));
                    }

                    Advance(scenario == "reopen after old deadline" || cleanup ? 2100 : 1500);
                    panel.SetSampling(true);
                    Assert.Contains("Not collected", Row(0), StringComparison.Ordinal);
                    if (cleanup)
                    {
                        Advance(2100);
                        AssertRows("Not collected", "Not collected");
                        close.Set();
                    }
                    else
                    {
                        AssertRows("Not collected", "Not collected");
                        if (scenario != "reopen and old read returns within deadline")
                        {
                            Advance(1999);
                            AssertRows("Not collected", "Not collected");
                            Advance(1);
                            AssertRows("Timed out", "Timed out");
                        }
                    }

                    release.Set();
                    if (scenario == "reopen and old read returns within deadline")
                    {
                        Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
                    }

                    Assert.True(Ui.PumpUntil(() =>
                    {
                        if (Volatile.Read(ref pdhCalls) < 2 || Volatile.Read(ref wmiCalls) < 2)
                        {
                            Advance(100);
                        }
                        return Row(0).Contains("56 W", StringComparison.Ordinal)
                            && Row(1).Contains("27.9", StringComparison.Ordinal);
                    }), panel.RowsText);
                    if (!cleanup)
                    {
                        Assert.DoesNotContain(displayed, rows => rows.Contains("55 W", StringComparison.Ordinal)
                            || rows.Contains("26.9", StringComparison.Ordinal));
                    }
                    return;
                }

                var firstPdh = firstStatus == ValueStatus.Ok ? "55 W" : StatusText(firstStatus);
                var firstWmi = firstStatus == ValueStatus.Ok ? "26.9" : StatusText(firstStatus);
                Assert.True(Ui.PumpUntil(() => Row(0).Contains(firstPdh, StringComparison.Ordinal)
                    && Row(1).Contains(firstWmi, StringComparison.Ordinal)), panel.RowsText);
                Advance(firstStatus == ValueStatus.Ok ? 2000 : 2300);
                WaitForCalls(2);
                if (scenario != "normal second read")
                {
                    AssertRows(firstPdh, firstWmi);
                }

                if (scenario is "returns after deadline" or "does not return")
                {
                    Advance(1999);
                    AssertRows(firstPdh, firstWmi);
                    Advance(1);
                    AssertRows("Timed out", "Timed out");
                    if (scenario == "does not return")
                    {
                        Assert.Equal(2, Volatile.Read(ref pdhCalls));
                        Assert.Equal(2, Volatile.Read(ref wmiCalls));
                        return;
                    }
                }
                else if (scenario == "returns before deadline")
                {
                    Advance(1999);
                    AssertRows(firstPdh, firstWmi);
                }
                else if (scenario == "returns late between timer ticks")
                {
                    Interlocked.Add(ref now, 2000);
                }

                release.Set();
                if (scenario is "returns after deadline" or "returns late between timer ticks")
                {
                    Assert.True(Ui.PumpUntil(() => Row(0).Contains("Timed out", StringComparison.Ordinal)
                        && Row(1).Contains("Timed out", StringComparison.Ordinal)), panel.RowsText);
                    // A fresh third read may start immediately; the second read must never be displayed.
                    Assert.True(Ui.PumpUntil(() =>
                    {
                        panel.RefreshSampling();
                        return Row(0).Contains("57 W", StringComparison.Ordinal)
                            && Row(1).Contains("28.9", StringComparison.Ordinal);
                    }), panel.RowsText);
                    Assert.DoesNotContain(displayed, rows => rows.Contains("56 W", StringComparison.Ordinal)
                        || rows.Contains("27.9", StringComparison.Ordinal));
                }
                else
                {
                    Assert.True(Ui.PumpUntil(() => Row(0).Contains("56 W", StringComparison.Ordinal)
                        && Row(1).Contains("27.9", StringComparison.Ordinal)), panel.RowsText);
                    Assert.DoesNotContain(displayed, rows => rows.Contains("Timed out", StringComparison.Ordinal));
                }
            }
            finally
            {
                panel.SetSampling(false);
                release.Set();
                close.Set();
                Assert.True(Ui.PumpUntil(() => CpuLivePanel.SamplingWorkersIdle));
            }

            (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) ReadThermal(CancellationToken token, CpuLiveRead read)
            {
                if (wmiCancellation)
                {
                    var point = CpuThermalZones.Read(token, () =>
                    {
                        WaitForRelease(Interlocked.Increment(ref wmiCalls));
                        throw new COMException("cancelled", unchecked((int)0x80041032));
                    }, _ => { }, read);
                    Volatile.Write(ref wmiStatus, (int)point.State.Measurement.Status);
                    return point;
                }

                if (cleanup && Volatile.Read(ref wmiCalls) == 0)
                {
                    return CpuThermalZones.Read(token, () =>
                    {
                        Interlocked.Increment(ref wmiCalls);
                        return new DeadlineWmiLocator();
                    }, obj =>
                    {
                        if (obj is Array)
                        {
                            wmiClosing.Set();
                            Assert.True(close.Wait(TimeSpan.FromSeconds(10)));
                        }
                    }, read);
                }

                return CpuLiveRead.Call(read, token, () =>
                {
                    var call = Interlocked.Increment(ref wmiCalls);
                    WaitForRelease(call);
                    var point = CpuThermalZones.Format(0, true, [new("TZ00", (uint)(2990 + 10 * call))], Utc());
                    return call == 1 && firstStatus != ValueStatus.Ok
                        ? (point.State with { Measurement = Value.Missing<double>(firstStatus, "WMI") }, []) : point;
                });
            }

            void WaitForRelease(int call)
            {
                if (call == waitOn && scenario != "normal second read")
                {
                    Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                }
            }

            void Advance(long milliseconds)
            {
                Interlocked.Add(ref now, milliseconds);
                panel.RefreshSampling();
            }

            void WaitForCalls(int count) => Assert.True(Ui.PumpUntil(() =>
                Volatile.Read(ref pdhCalls) == count && Volatile.Read(ref wmiCalls) == count));

            string Row(int index) => panel.RowsText.Split(Environment.NewLine)[index];
            void AssertRows(string pdh, string wmi)
            {
                Assert.Contains(pdh, Row(0), StringComparison.Ordinal);
                Assert.Contains(wmi, Row(1), StringComparison.Ordinal);
            }
        });

        static string StatusText(ValueStatus status) => Strings.Get("gui.perf.live." + status.ToString().ToLowerInvariant());
    }

    private sealed class DeadlineWmiLocator
    {
        public DeadlineWmiLocator ConnectServer(string server, string scope) => this;
        public object[] ExecQuery(string query, string dialect, int flags) => [];
    }

    private sealed class CpuSamplingClock
    {
        private long _now = 10_000;
        public long Read() => Volatile.Read(ref _now);

        public void Advance(CpuLivePanel? panel, long milliseconds)
        {
            Interlocked.Add(ref _now, milliseconds);
            panel?.RefreshSampling();
        }
    }
}

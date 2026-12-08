using System.Collections;
using PcMieru.Core;
using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public partial class DataAndPagesTests
{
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
                clock.Advance(null, 2000);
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

    private sealed class NativePdh(Action<string> observe, bool moreData, Action? dispose = null) : ITimedPdhQuery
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

        public uint Collect(out long utcFileTime)
        {
            utcFileTime = DateTimeOffset.UtcNow.ToFileTime();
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

    private sealed class NativeWmi(Action<string> observe)
    {
        public NativeWmiObject Zone { get; } = new(observe, schema: false);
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
            return new NativeWmiItems(observe, "results", Zone);
        }

        public NativeWmiObject Get(string name, int flags)
        {
            observe("WMI schema");
            return Schema;
        }
    }

    private sealed class NativeWmiItems(Action<string> observe, string name, object item) : IEnumerable
    {
        public IEnumerator GetEnumerator()
        {
            observe($"WMI {name} enumerator");
            return new Enumerator(observe, name, item);
        }

        private sealed class Enumerator(Action<string> observe, string name, object item) : IEnumerator
        {
            private bool _moved;
            public object Current
            {
                get
                {
                    observe($"WMI {name} Current");
                    return item;
                }
            }

            public bool MoveNext()
            {
                observe($"WMI {name} MoveNext");
                var first = !_moved;
                _moved = true;
                return first;
            }

            public void Reset() => throw new NotSupportedException();
        }
    }

    private sealed class NativeWmiObject(Action<string> observe, bool schema)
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
            return new NativeWmiProperty(observe, property);
        }
    }

    private sealed class NativeWmiProperty(Action<string> observe, string property)
    {
        public object Value
        {
            get
            {
                observe($"WMI {property} value");
                return property == "instance name" ? "TZ00" : 3000u;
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

using System.Runtime.InteropServices;
using PcMieru.Core;
using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public partial class DataAndPagesTests
{
    [Fact]
    public void WMI_session_connects_once_and_releases_the_connection_only_at_its_end()
    {
        var calls = new List<string>();
        var wmi = new NativeWmi(calls.Add);
        var released = new List<object?>();
        var session = new CpuThermalZones.Session(wmi.Open, released.Add);
        var first = session.Read(CancellationToken.None, null);
        var second = session.Read(CancellationToken.None, null);

        Assert.Equal(ValueStatus.Ok, first.State.Measurement.Status);
        Assert.Equal(ValueStatus.Ok, second.State.Measurement.Status);
        Assert.Equal(1, calls.Count(call => call == "WMI locator"));
        Assert.Equal(1, calls.Count(call => call == "WMI connect"));
        Assert.Equal(2, calls.Count(call => call == "WMI query"));
        // Each read released its own query result, enumerator and class object, and never the connection.
        Assert.NotEmpty(released);
        Assert.DoesNotContain(released, item => ReferenceEquals(item, wmi));

        session.Dispose();
        Assert.Equal(2, released.Count(item => ReferenceEquals(item, wmi)));
        Assert.Throws<ObjectDisposedException>(() => session.Read(CancellationToken.None, null));
        session.Dispose();
        Assert.Equal(2, released.Count(item => ReferenceEquals(item, wmi)));
    }

    [Fact]
    public void WMI_session_drops_the_connection_of_a_read_that_failed_and_connects_again()
    {
        var calls = new List<string>();
        var queries = 0;
        var wmi = new NativeWmi(call =>
        {
            calls.Add(call);
            if (call == "WMI query" && ++queries == 1)
            {
                throw new COMException(null, unchecked((int)0x80041001));
            }
        });
        var released = new List<object?>();
        using var session = new CpuThermalZones.Session(wmi.Open, released.Add);

        Assert.Equal(ValueStatus.Error, session.Read(CancellationToken.None, null).State.Measurement.Status);
        Assert.Equal(2, released.Count(item => ReferenceEquals(item, wmi)));
        Assert.Equal(ValueStatus.Ok, session.Read(CancellationToken.None, null).State.Measurement.Status);
        Assert.Equal(2, calls.Count(call => call == "WMI locator"));
        Assert.Equal(2, calls.Count(call => call == "WMI connect"));
        Assert.Equal(2, released.Count(item => ReferenceEquals(item, wmi)));
    }

    [Fact]
    public void WMI_session_closed_during_a_read_releases_the_connection_when_that_read_ends()
    {
        var released = new List<object?>();
        CpuThermalZones.Session? session = null;
        var releasedWhileReading = -1;
        var wmi = new NativeWmi(call =>
        {
            if (call == "WMI query")
            {
                session!.Dispose();
                releasedWhileReading = released.Count(item => item is NativeWmi);
            }
        });
        session = new CpuThermalZones.Session(wmi.Open, released.Add);

        Assert.Equal(ValueStatus.Ok, session.Read(CancellationToken.None, null).State.Measurement.Status);
        Assert.Equal(0, releasedWhileReading);
        Assert.Equal(2, released.Count(item => ReferenceEquals(item, wmi)));
    }
}

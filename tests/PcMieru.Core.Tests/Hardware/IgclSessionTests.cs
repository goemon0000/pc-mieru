using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>
/// The one open IGCL library: opened on first need, kept, a failed open retried only after the wait, and a stale one (device lost, LUID gone after a
/// driver restart) closed and opened again on the same wait, never at once in a loop and never leaked.
/// </summary>
public class IgclSessionTests
{
    private const long Retry = 60_000;

    private sealed class Lib(int number)
    {
        public int Number { get; } = number;

        public bool Closed { get; set; }
    }

    private sealed class Rig
    {
        public long Now = 1_000_000;
        public int OpenCalls;
        public readonly List<Lib> Opened = [];
        public Func<(Lib? Value, string Reason, ValueStatus Status)>? Next;
        public bool CloseThrows;

        public IgclSession<Lib> Session { get; }

        public Rig()
        {
            Session = new IgclSession<Lib>(
                () =>
                {
                    OpenCalls++;
                    if (Next is not null)
                    {
                        return Next();
                    }

                    var lib = new Lib(OpenCalls);
                    Opened.Add(lib);
                    return (lib, string.Empty, ValueStatus.Ok);
                },
                l =>
                {
                    l.Closed = true;
                    if (CloseThrows)
                    {
                        throw new InvalidOperationException("ctlClose blew up");
                    }
                },
                () => Now,
                Retry);
        }
    }

    private static VendorNumber Ok(double n) => VendorNumber.Of(n);

    private static IgclDetailRaw Raw(VendorNumber? gpuMhz = null, VendorText? vram = null) =>
        new(Ok(4), Ok(8), Ok(4), Ok(16), gpuMhz ?? Ok(2000), Ok(8000), Ok(60), VendorNumber.Missing, VendorNumber.Missing, VendorNumber.Missing,
            vram ?? VendorText.Of("GDDR6"), Ok(1), Ok(2));

    [Fact]
    public void TheLibraryIsOpenedOnceAndKept()
    {
        var rig = new Rig();
        var first = rig.Session.Get(out _, out var status);
        rig.Now += 5 * Retry;
        var second = rig.Session.Get(out _, out _);
        Assert.Same(first, second);
        Assert.Equal(ValueStatus.Ok, status);
        Assert.Equal(1, rig.OpenCalls);
        Assert.Equal(1, rig.Session.Opens);
    }

    [Fact]
    public void AFailedOpenIsRetriedOnlyAfterTheWaitAndKeepsItsReason()
    {
        var rig = new Rig { Next = () => (null, "ControlLib.dll is not installed", ValueStatus.Unsupported) };
        Assert.Null(rig.Session.Get(out var why, out var status));
        Assert.Equal("ControlLib.dll is not installed", why);
        Assert.Equal(ValueStatus.Unsupported, status);

        rig.Now += Retry - 1;
        Assert.Null(rig.Session.Get(out why, out status));
        Assert.Equal("ControlLib.dll is not installed", why);
        Assert.Equal(1, rig.OpenCalls);

        rig.Now += 1;
        rig.Next = null;
        Assert.NotNull(rig.Session.Get(out _, out _));
        Assert.Equal(2, rig.OpenCalls);
        Assert.Equal(1, rig.Session.Opens);
    }

    [Fact]
    public void ADeviceLostLibraryIsClosedAndOpenedAgainOnlyAfterTheWait()
    {
        var rig = new Rig();
        var old = rig.Session.Get(out _, out _)!;

        rig.Session.Invalidate("device lost");

        Assert.True(old.Closed);
        // At once nothing is opened and the caller is told why.
        Assert.Null(rig.Session.Get(out var why, out var status));
        Assert.Contains("device lost", why);
        Assert.Equal(ValueStatus.Error, status);
        Assert.Equal(1, rig.OpenCalls);

        rig.Now += Retry;
        var fresh = rig.Session.Get(out _, out _);
        Assert.NotNull(fresh);
        Assert.NotSame(old, fresh);
        Assert.Equal(2, rig.OpenCalls);
        Assert.Equal(2, rig.Session.Opens);
    }

    [Fact]
    public void ALibraryThatKeepsGoingStaleIsNotReopenedInAHotLoop()
    {
        var rig = new Rig();
        for (var i = 0; i < 4; i++)
        {
            var lib = rig.Session.Get(out _, out _);
            Assert.NotNull(lib);
            rig.Session.Invalidate("device lost");
            Assert.Null(rig.Session.Get(out _, out _));
            Assert.Null(rig.Session.Get(out _, out _));
            rig.Now += Retry;
        }

        // one open per wait, every older one closed: nothing leaks
        Assert.Equal(4, rig.OpenCalls);
        Assert.All(rig.Opened, l => Assert.True(l.Closed));
    }

    [Fact]
    public void ACloseThatThrowsStillLetsTheSessionRecover()
    {
        var rig = new Rig { CloseThrows = true };
        rig.Session.Get(out _, out _);
        rig.Session.Invalidate("device lost");
        rig.Now += Retry;
        Assert.NotNull(rig.Session.Get(out _, out _));
        Assert.Equal(2, rig.Session.Opens);
    }

    [Fact]
    public void InvalidatingWithNothingOpenOpensNothingAndClosesNothing()
    {
        var rig = new Rig();
        rig.Session.Invalidate("the adapter's LUID is no longer listed");
        Assert.Empty(rig.Opened);
        Assert.Equal(0, rig.OpenCalls);
    }

    [Fact]
    public void AnyValueThatFailedWithDeviceLostMakesTheReadingStale()
    {
        Assert.False(IgclSession<Lib>.IsStale(Raw()));
        Assert.True(IgclSession<Lib>.IsStale(Raw(gpuMhz: VendorNumber.Failed(IgclResult.DeviceLost))));
        Assert.True(IgclSession<Lib>.IsStale(Raw(vram: VendorText.Failed(IgclResult.DeviceLost))));
    }

    [Fact]
    public void OtherFailuresAreNotStaleSoAnUnsupportedValueDoesNotRestartTheLibrary()
    {
        Assert.False(IgclSession<Lib>.IsStale(Raw(gpuMhz: VendorNumber.Failed(IgclResult.UnsupportedFeature))));
        Assert.False(IgclSession<Lib>.IsStale(Raw(gpuMhz: VendorNumber.Missing)));
    }

    [Fact]
    public void OnlyALuidThatIsNoLongerListedMakesAMatchStale()
    {
        Assert.True(IgclSession<Lib>.IsStale(IgclMatchResult.NoLuid("gone")));
        Assert.False(IgclSession<Lib>.IsStale(IgclMatchResult.No("igcl-ambiguous", "two")));
        Assert.False(IgclSession<Lib>.IsStale(IgclMatchResult.Yes(0)));
    }
}

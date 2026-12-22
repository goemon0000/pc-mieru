using PcMieru.Core.Hardware.Native;
using State = PcMieru.Core.Hardware.Native.DeviceInfoSet.StepState;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>A device list that broke off, or left an entry out, must not look like a complete one.</summary>
public class DeviceWalkTests
{
    private static (List<uint> Items, int Unread, int Steps) Walk(params State[] states)
    {
        var unread = 0;
        var steps = 0;
        var items = DeviceInfoSet.Walk<uint>(i =>
        {
            steps++;
            return (states[(int)i], i);
        }, () => unread++).ToList();
        return (items, unread, steps);
    }

    [Fact]
    public void A_list_read_to_its_end_is_complete()
    {
        var (items, unread, _) = Walk(State.Item, State.Item, State.End);
        Assert.Equal([0u, 1u], items);
        Assert.Equal(0, unread);
    }

    [Fact]
    public void An_unread_entry_is_reported_and_the_next_one_is_still_read()
    {
        var (items, unread, _) = Walk(State.Item, State.Unread, State.Item, State.End);
        Assert.Equal([0u, 2u], items);
        Assert.Equal(1, unread);
    }

    [Fact]
    public void A_list_that_breaks_off_is_reported_and_not_asked_again()
    {
        var (items, unread, steps) = Walk(State.Item, State.Failed, State.Item);
        Assert.Equal([0u], items);
        Assert.Equal(1, unread);
        Assert.Equal(2, steps);
    }
}

using PcMieru.Party.Game;
using PcMieru.Party.Hardware;

namespace PcMieru.Party.Core.Tests;

/// <summary>
/// INV-03: the "let it go" button is drawn while the card is absent, and answered after the confirmation. If the card is plugged in again while the
/// question is open, the answer must not retire the number of a card that is in use.
/// </summary>
public class GpuSlotForgetGuardTests
{
    private const long GiB = 1L << 30;

    private static BoardGpu Gpu(string id, string name, long vram, uint bus) => new(id, name, 10, 1, vram, bus);

    private static BoardFrame Frame(params BoardGpu[] gpus) =>
        new(8, 10, null, gpus, null, new BoardDisk(null, false), new BoardNet(null, null, false)) { AllGpus = gpus };

    private static (GpuSlotMap Map, PartyState State) TwoCardsRemembered()
    {
        var state = new PartyState();
        state.Migrate();
        state.Experience["gpu#0"] = 100;
        state.Experience["gpu#1"] = 101;
        var map = new GpuSlotMap([new GpuSlotRecord(0, "A", 8 * GiB, 1u), new GpuSlotRecord(1, "B", 8 * GiB, 2u)]);
        state.GpuSlots = [.. map.Records];
        return (map, state);
    }

    [Fact]
    public void A_card_plugged_in_again_while_the_question_is_open_keeps_its_number_and_its_progress()
    {
        var (map, state) = TwoCardsRemembered();
        var a = Gpu("a", "A", 8 * GiB, 1u);
        var b = Gpu("b", "B", 8 * GiB, 2u);

        // The button was drawn from this frame: card B is out, its slot has no card.
        var whenDrawn = map.ApplyTo(state, Frame(a));
        Assert.DoesNotContain(whenDrawn.Adapters, x => x.Slot == 1);

        // The question is open; B is plugged in again and the window takes the next sample.
        var now = map.ApplyTo(state, Frame(a, b));
        Assert.Contains(now.Adapters, x => x.Slot == 1);

        // The answer is OK: the window asks with the frame as it is now.
        Assert.False(map.ForgetSlotIfAbsent(state, 1, now));
        Assert.False(state.GpuSlots.Single(r => r.Slot == 1).Retired);
        Assert.False(map.Records.Single(r => r.Slot == 1).Retired);

        var later = map.ApplyTo(state, Frame(a, b));
        Assert.Equal([0, 1], later.Adapters.Select(static x => x.Slot).ToArray());
        Assert.Equal(["gpu#0", "gpu#1"], later.EarningKeys);
        Assert.Equal(101, state.Experience["gpu#1"]);
    }

    [Fact]
    public void A_card_that_is_still_out_is_let_go_as_before()
    {
        var (map, state) = TwoCardsRemembered();
        var now = map.ApplyTo(state, Frame(Gpu("a", "A", 8 * GiB, 1u)));

        Assert.True(map.ForgetSlotIfAbsent(state, 1, now));

        Assert.True(state.GpuSlots.Single(r => r.Slot == 1).Retired);
        Assert.Equal(101, state.Experience["gpu#1"]);    // forgetting keeps the progress, as ForgetSlot always did
        Assert.False(map.ForgetSlotIfAbsent(state, 1, now));    // a second answer changes nothing
    }
}

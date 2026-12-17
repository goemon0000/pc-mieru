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

    private static BoardFrame Frame(params BoardGpu[]? gpus) =>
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

        // The button was drawn from this frame: card B is out, its slot has no card. The window keeps the newest frame in a field (here: board).
        var board = map.ApplyTo(state, Frame(a));
        Assert.True(board.IsKnownAbsent(1));

        // The question is open; B is plugged in again and the window takes the next sample. The answer is OK.
        var forgotten = map.ForgetSlotAfterConfirm(state, 1,
            () =>
            {
                board = map.ApplyTo(state, Frame(a, b));
                return true;
            },
            () => board);

        Assert.False(forgotten);
        Assert.False(state.GpuSlots.Single(r => r.Slot == 1).Retired);
        Assert.False(map.Records.Single(r => r.Slot == 1).Retired);
        var later = map.ApplyTo(state, Frame(a, b));
        Assert.Equal([0, 1], later.Adapters.Select(static x => x.Slot).ToArray());
        Assert.Equal(["gpu#0", "gpu#1"], later.EarningKeys);
        Assert.Equal(101, state.Experience["gpu#1"]);
    }

    [Fact]
    public void A_card_that_is_still_out_is_let_go_as_before_and_a_refusal_changes_nothing()
    {
        var (map, state) = TwoCardsRemembered();
        var board = map.ApplyTo(state, Frame(Gpu("a", "A", 8 * GiB, 1u)));

        Assert.False(map.ForgetSlotAfterConfirm(state, 1, () => false, () => board));    // cancelled
        Assert.False(state.GpuSlots.Single(r => r.Slot == 1).Retired);

        Assert.True(map.ForgetSlotAfterConfirm(state, 1, () => true, () => board));

        Assert.True(state.GpuSlots.Single(r => r.Slot == 1).Retired);
        Assert.Equal(101, state.Experience["gpu#1"]);    // forgetting keeps the progress, as ForgetSlot always did
        Assert.False(map.ForgetSlotAfterConfirm(state, 1, () => true, () => board));    // a second answer changes nothing
    }

    [Fact]
    public void A_frame_whose_gpu_list_could_not_be_read_calls_no_card_absent_and_lets_none_go()
    {
        var (map, state) = TwoCardsRemembered();
        var records = state.GpuSlots.ToArray();

        var unknown = map.ApplyTo(state, Frame(null));

        Assert.True(unknown.ListUnknown);
        Assert.Empty(unknown.Adapters);
        Assert.False(unknown.IsKnownAbsent(0));    // the data tab draws no "let it go" button from such a frame
        Assert.False(unknown.IsKnownAbsent(1));
        Assert.False(map.ForgetSlotAfterConfirm(state, 1, () => true, () => unknown));
        Assert.False(map.ForgetSlotAfterConfirm(state, 0, () => true, () => unknown));
        Assert.Equal(records, state.GpuSlots);
        Assert.Equal(records, map.Records);
    }

    [Fact]
    public void A_list_that_was_read_and_is_empty_is_still_a_list_and_a_slotless_card_holds_no_slot()
    {
        var (map, state) = TwoCardsRemembered();

        var empty = map.ApplyTo(state, Frame());
        Assert.False(empty.ListUnknown);
        Assert.True(empty.IsKnownAbsent(0));
        Assert.True(empty.IsKnownAbsent(1));

        var slotless = new GpuSlotFrame([new GpuSlotAssignment("x", null, true)], [], false);
        Assert.False(slotless.ListUnknown);
        Assert.True(slotless.IsKnownAbsent(1));
        Assert.True(map.ForgetSlotAfterConfirm(state, 1, () => true, () => slotless));
    }
}

using PcMieru.Wire;

namespace PcMieru.Gui.Tests;

/// <summary>
/// INV-09: a hand-written gui.ini value must not flip a privacy flag whose default is true.
/// INV-07: the "Raise the priority?" confirmation appears only for a real raise.
/// </summary>
public sealed class InversionRound2Tests
{
    private static GuiSettings WithLine(string line)
    {
        var settings = new GuiSettings();
        settings.Apply(line);
        return settings;
    }

    [Theory]
    [InlineData("1", true, true)]
    [InlineData("1", false, true)]
    [InlineData("0", true, false)]
    [InlineData("0", false, false)]
    [InlineData("true", true, true)]
    [InlineData("true", false, false)]
    [InlineData("yes", true, true)]
    [InlineData("yes", false, false)]
    [InlineData("", true, true)]
    [InlineData("", false, false)]
    [InlineData("on", true, true)]
    [InlineData("on", false, false)]
    public void GetBool_reads_only_1_and_0_and_falls_back_on_other_text(string text, bool fallback, bool expected)
    {
        Assert.Equal(expected, WithLine("diag.redact=" + text).GetBool("diag.redact", fallback));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetBool_returns_the_fallback_for_a_missing_key(bool fallback)
    {
        Assert.Equal(fallback, new GuiSettings().GetBool("diag.redact", fallback));
    }

    [Theory]
    // current base priority (4 idle, 6 below, 8 normal, 10 above, 13 high), target, expected "ask the raise question"
    [InlineData(13, SettablePriority.AboveNormal, false)] // High -> AboveNormal is a lowering
    [InlineData(13, SettablePriority.High, false)]        // same level
    [InlineData(10, SettablePriority.AboveNormal, false)] // same level
    [InlineData(10, SettablePriority.High, true)]
    [InlineData(8, SettablePriority.AboveNormal, true)]
    [InlineData(8, SettablePriority.High, true)]
    [InlineData(6, SettablePriority.AboveNormal, true)]
    [InlineData(4, SettablePriority.High, true)]
    [InlineData(13, SettablePriority.Normal, false)]      // never asked, lowering
    [InlineData(4, SettablePriority.Normal, false)]       // a raise, but the old code never asked for Normal
    [InlineData(6, SettablePriority.Normal, false)]
    [InlineData(13, SettablePriority.Idle, false)]
    [InlineData(8, SettablePriority.BelowNormal, false)]
    [InlineData(4, SettablePriority.BelowNormal, false)]
    public void Raise_confirmation_only_for_a_real_raise_to_above_normal_or_high(int current, SettablePriority target, bool expected)
    {
        Assert.Equal(expected, ProcessesPage.IsRaiseToConfirm(current, target));
    }

    [Theory]
    // saved choice, per-core values available, expected shown state of the box
    [InlineData(true, false, false)] // the INV-08 case: saved on, values empty -> shown unchecked
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void PerCore_box_is_shown_checked_only_with_a_saved_choice_and_values(bool saved, bool available, bool expected)
    {
        Assert.Equal(expected, PerformancePage.ShownPerCoreChecked(saved, available));
    }

    [Fact]
    public async Task PerCore_box_follows_the_values_without_touching_the_saved_choice()
    {
        using var _ = Harness.Locale(Language.En);
        var full = await Harness.FakeSnapshotAsync();
        Assert.True(full.System.Cpu.PerLogicalPercent.Count > 0, "the fake snapshot has no per-core values");
        var empty = full with { System = full.System with { Cpu = full.System.Cpu with { PerLogicalPercent = [] } } };

        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        using var pump = new SnapshotPump(services);
        using var theme = new ThemeService(ThemeMode.Light);
        var settings = new GuiSettings();
        settings.SetBool("perf.percore", true);
        var context = new GuiContext(services, pump, theme, settings);
        using var performance = new PerformancePage(context);
        Assert.NotEqual(IntPtr.Zero, performance.Handle);
        performance.OnActivated();

        // Before any sample: no values, so unchecked and disabled, and the saved choice is untouched.
        Assert.False(performance.PerCoreBox.Checked);
        Assert.False(performance.PerCoreBox.Enabled);
        Assert.True(settings.GetBool("perf.percore", false));

        performance.FeedForTest(empty);
        Assert.True(performance.Current is { Kind: PerfKind.Cpu }, "the first panel is not the CPU");
        Assert.False(performance.PerCoreBox.Checked);
        Assert.False(performance.PerCoreBox.Enabled);
        Assert.False(performance.CoresShown);
        Assert.True(settings.GetBool("perf.percore", false));

        // The values come back: the saved choice shows again and the per-core graphs are on screen.
        performance.FeedForTest(full);
        Assert.True(performance.PerCoreBox.Enabled);
        Assert.True(performance.PerCoreBox.Checked);
        Assert.True(performance.CoresShown);
        Assert.True(settings.GetBool("perf.percore", false));

        // Gone again: back to the total, still saved as on.
        performance.FeedForTest(empty);
        Assert.False(performance.PerCoreBox.Checked);
        Assert.False(performance.CoresShown);
        Assert.True(settings.GetBool("perf.percore", false));

        // A click by the user is the only thing that changes the saved choice.
        performance.FeedForTest(full);
        performance.PerCoreBox.Checked = false;
        Assert.False(settings.GetBool("perf.percore", true));
        Assert.False(performance.CoresShown);
        performance.FeedForTest(empty);
        performance.FeedForTest(full);
        Assert.False(performance.PerCoreBox.Checked);
        Assert.False(settings.GetBool("perf.percore", true));
        performance.PerCoreBox.Checked = true;
        Assert.True(settings.GetBool("perf.percore", false));
        Assert.True(performance.CoresShown);
    }
}

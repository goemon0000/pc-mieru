using System.Reflection;
using PcMieru.Core;
using PcMieru.Core.Collection;

namespace PcMieru.Gui.Tests;

public partial class DataAndPagesTests
{
    [Fact]
    public void Cpu_live_rows_are_formatted_again_only_when_their_inputs_change()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var panel = new CpuLivePanel(new GuiContext(services, pump, theme, new GuiSettings()), 8, manualSampling: true);
            panel.ApplyLanguage();
            var text = panel.RowsText;
            var formatted = CpuLivePanel.FormatPasses;

            panel.RenderPoint();
            panel.RenderPoint();
            Assert.Equal(formatted, CpuLivePanel.FormatPasses);
            Assert.Equal(text, panel.RowsText);

            // A new language is not one of the inputs, so it must force a pass.
            panel.ApplyLanguage();
            Assert.Equal(formatted + 1, CpuLivePanel.FormatPasses);
            Assert.Equal(text, panel.RowsText);
        });
    }

    [Fact]
    public void Cpu_live_rows_are_formatted_again_when_the_pdh_state_changes()
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale();
            using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            using var pump = new SnapshotPump(services);
            using var theme = new ThemeService(ThemeMode.Light);
            using var panel = new CpuLivePanel(new GuiContext(services, pump, theme, new GuiSettings()), 8, manualSampling: true);
            panel.ApplyLanguage();
            var before = panel.RowsText;
            var formatted = CpuLivePanel.FormatPasses;
            var setPdhPoint = typeof(CpuLivePanel).GetMethod("SetPdhPoint", BindingFlags.Instance | BindingFlags.NonPublic)!;

            setPdhPoint.Invoke(panel, [null, ValueStatus.Error]);
            Assert.Equal(formatted + 1, CpuLivePanel.FormatPasses);
            Assert.NotEqual(before, panel.RowsText);

            // The same state again is not a change.
            setPdhPoint.Invoke(panel, [null, ValueStatus.Error]);
            Assert.Equal(formatted + 1, CpuLivePanel.FormatPasses);

            setPdhPoint.Invoke(panel, [null, ValueStatus.Timeout]);
            Assert.Equal(formatted + 2, CpuLivePanel.FormatPasses);
        });
    }
}

using System.Globalization;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Tests;

/// <summary>0.8.0 unit 0-E: the report is machine-readable text; its numbers are written the same under every region of the PC (the language changes the words, never the figures).</summary>
public class ReportCultureTests
{
    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    [InlineData(Language.Qps)]
    public async Task The_report_markdown_does_not_change_with_the_region(Language language)
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true, Redact = true, Clock = static () => Fixture.FixedTime });
        var report = await services.Insights.GetReportAsync(new ReportOptions(DurationSec: 0));
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var baseline = ReportMarkdown.Render(report, language);
            foreach (var region in new[] { "de-DE", "fr-FR", "ru-RU", "ja-JP" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
                Assert.Equal(baseline, ReportMarkdown.Render(report, language));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}

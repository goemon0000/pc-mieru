using System.Globalization;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Tests;

/// <summary>
/// 0.8.0 unit 0-E: the report is machine-readable text; its numbers are written the same under every region of the PC (the language changes the words, never the figures).
/// The report is BUILT inside each region too (the sentences of an observation carry numbers, ObservationRules.N), not only rendered there.
/// </summary>
public class ReportCultureTests
{
    private static readonly string[] Regions = ["de-DE", "fr-FR", "ru-RU", "ja-JP"];

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    [InlineData(Language.Qps)]
    public async Task The_report_markdown_does_not_change_with_the_region(Language language)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var baseline = await BuildAndRenderAsync(language);
            foreach (var region in Regions)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
                Assert.Equal(baseline, await BuildAndRenderAsync(language));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task The_evidence_text_of_the_observations_does_not_change_with_the_region()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var baseline = await EvidenceAsync();
            Assert.NotEmpty(baseline);
            foreach (var region in Regions)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
                Assert.Equal(baseline, await EvidenceAsync());
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static async Task<string> BuildAndRenderAsync(Language language)
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true, Redact = true, Clock = static () => Fixture.FixedTime });
        var report = await services.Insights.GetReportAsync(new ReportOptions(DurationSec: 0));
        return ReportMarkdown.Render(report, language);
    }

    private static async Task<string> EvidenceAsync()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true, Redact = true, Clock = static () => Fixture.FixedTime });
        var report = await services.Insights.GetReportAsync(new ReportOptions(DurationSec: 0));
        return string.Join("\n", report.Summary.Observations.Select(o => o.Id + "|" + string.Join(";", o.Args.Select(a => a.Key + "=" + a.Value)) + "|" + string.Join(";", o.Evidence.Select(e => e.Metric + "=" + e.Value + e.Unit))));
    }
}

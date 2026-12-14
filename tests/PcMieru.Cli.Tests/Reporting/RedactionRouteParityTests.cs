using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;
using PcMieru.TestSupport;

namespace PcMieru.Cli.Tests.Reporting;

/// <summary>
/// The report (JSON and Markdown), the MCP get_hardware_details and the GUI text copy must hide the same things (0.7.10). They used to have
/// three different routes: the report had the whole-value rule, the MCP detail and the GUI copy only the echo cut. Now each one goes through
/// <see cref="SerialMatcher.ScrubField(string, string, string)"/>. The table (tests/Shared/RedactionCases.cs, also read by the GUI tests)
/// says, for one synthetic machine per row, what every output must do with the value; this class checks the JSON, the Markdown and the MCP
/// against it, and that they agree with each other except where the table names an exception. Synthetic values only.
/// </summary>
public class RedactionRouteParityTests
{
    private static SimpleRedactor Redactor() => new(new RedactionContext("alice", "ALICE-PC", @"C:\Users\alice"), true);

    private static async Task<(ReportBuilder Builder, ReportDocument Document)> BuildAsync()
    {
        using var services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
        var builder = new ReportBuilder(
            services.Get<ISnapshotSource>(),
            services.Observations,
            services.Get<IHardwareProvider>(),
            services.Get<IStorageHealthProvider>(),
            Redactor(),
            static () => new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc));
        return (builder, await builder.BuildAsync(new ReportOptions(0)));
    }

    private static ReportDocument With(ReportDocument document, RedactionCase c, string? value = null) =>
        document with { Hardware = RedactionCases.Apply(document.Hardware!, c, value) };

    private static async Task<RedactionVerdict> JsonVerdictAsync(RedactionCase c)
    {
        var (builder, document) = await BuildAsync();
        string Render(string? value, bool redact) => builder.RenderJson(With(document, c, value), redact).ToJsonString();
        return RedactionCases.Verdict(c.Probe, Render(null, false), Render(null, true), Render(RedactionCases.NeutralValue, false), Render(RedactionCases.NeutralValue, true));
    }

    private static async Task<RedactionVerdict> MarkdownVerdictAsync(RedactionCase c)
    {
        var (builder, document) = await BuildAsync();
        string Render(string? value, bool redact) => builder.RenderMarkdown(With(document, c, value), Language.En, redact);
        return RedactionCases.Verdict(c.Probe, Render(null, false), Render(null, true), Render(RedactionCases.NeutralValue, false), Render(RedactionCases.NeutralValue, true));
    }

    private static async Task<RedactionVerdict> McpVerdictAsync(RedactionCase c)
    {
        // the MCP detail has the board product and nothing of the other four fields
        if (c.Field != RedactionCases.BoardProduct)
        {
            return RedactionVerdict.NotShown;
        }

        async Task<string> Page(string product, bool knowsSerials)
        {
            var table = McpHardwareDetailsEchoTests.Firmware("Fake Computer Co.", "F31", product, "rev 1.xx", "FK5600-32G-01", "FK5600-32G-02",
                systemSerial: c.Owner == SerialOwner.System ? c.Serial : "SYSA7K1QX",
                boardSerial: c.Owner == SerialOwner.Board ? c.Serial : "BRDB3M9ZT",
                memorySerial: c.Owner == SerialOwner.Memory ? c.Serial : "MEMD8R4YU");
            // "plain" is the page of a server that knows no serial: nothing is cut from it, so it shows where the field is
            var reply = await McpHardwareDetailsEchoTests.CallAsync("board", table, serialsOf: knowsSerials ? null : _ => SerialMatcher.Empty);
            return McpHardwareDetailsEchoTests.Data(reply).ToJsonString();
        }

        return RedactionCases.Verdict(c.Probe,
            await Page(c.Value, false), await Page(c.Value, true),
            await Page(RedactionCases.NeutralValue, false), await Page(RedactionCases.NeutralValue, true));
    }

    public static IEnumerable<object[]> Names => RedactionCases.Names;

    [Fact]
    public void The_table_has_an_exception_note_for_every_row_where_the_outputs_differ_and_for_no_other()
    {
        foreach (var c in RedactionCases.All)
        {
            var agree = c.Shown.Distinct().Count() <= 1;
            Assert.True(agree == (c.Exception is null), c.Name + (agree ? ": has an exception note but the outputs agree" : ": the outputs differ and no exception says why"));
        }

        // the known limit stays in the table, not silently dropped
        Assert.Contains(RedactionCases.All, c => c.Exception is not null && c.Mcp == RedactionVerdict.Kept && c.Json == RedactionVerdict.Hidden);
        Assert.Contains(RedactionCases.All, c => c.Owner == SerialOwner.Storage);
        Assert.Contains(RedactionCases.All, c => c.Owner == SerialOwner.Monitor);
    }

    [Fact]
    public void The_table_covers_the_five_whole_value_fields_and_the_synthetic_cases_of_the_task()
    {
        Assert.Equal(
            [RedactionCases.BoardProduct, RedactionCases.ChassisVersion, RedactionCases.Family, RedactionCases.Sku, RedactionCases.Version],
            RedactionCases.All.Select(c => c.Field).Distinct().Order().ToArray());
        foreach (var name in new[] { "letters-only serial as the whole", "serial with digits as the whole", "serial with digits inside", "letters-only serial inside",
                     "maker name", "Default string", "shorter than 6", "model name" })
        {
            Assert.Contains(RedactionCases.All, c => c.Name.Contains(name, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_report_JSON_does_what_the_table_says(string name)
    {
        var c = RedactionCases.Get(name);
        Assert.Equal(c.Json, await JsonVerdictAsync(c));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_report_Markdown_does_what_the_table_says(string name)
    {
        var c = RedactionCases.Get(name);
        Assert.Equal(c.Markdown, await MarkdownVerdictAsync(c));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_MCP_hardware_detail_does_what_the_table_says(string name)
    {
        var c = RedactionCases.Get(name);
        Assert.Equal(c.Mcp, await McpVerdictAsync(c));
    }

    /// <summary>The comparison itself: the verdicts really read from the three outputs agree where the field is printed, and differ only where the table says so.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_report_the_MCP_detail_and_the_Markdown_agree_except_where_the_table_names_an_exception(string name)
    {
        var c = RedactionCases.Get(name);
        var read = new[] { await JsonVerdictAsync(c), await MarkdownVerdictAsync(c), await McpVerdictAsync(c) }
            .Where(v => v != RedactionVerdict.NotShown).Distinct().ToArray();
        if (c.Exception is null)
        {
            Assert.True(read.Length == 1, name + ": the outputs disagree: " + string.Join(", ", read));
        }
        else
        {
            Assert.True(read.Length > 1, name + ": the table names an exception but the outputs agree");
        }
    }
}

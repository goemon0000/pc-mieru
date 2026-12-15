using System.Text.Json.Nodes;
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

    /// <summary>The fake machine with the case written into it that answers each category with that category only, as the real provider does.</summary>
    private sealed class NarrowingInsights(IReadOnlyInsights inner, RedactionCase c, string? value) : DelegatingInsights(inner)
    {
                public override Task<HardwareInfo> GetHardwareAsync(HardwareCategory category, CancellationToken ct = default)
        {
            var whole = RedactionCases.Apply(FakeHardwareData.Create(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc)), c, value);
            return Task.FromResult(RedactionCases.Narrow(whole, category));
        }
    }

    /// <summary>The text of get_hardware asked for the one category the field is in, through the server (its own redactor, or none).</summary>
    private static async Task<string> GetHardwarePageAsync(RedactionCase c, string? value, bool redact)
    {
        using var services = McpRun.Services(redact);
        var insights = new NarrowingInsights(services.Insights, c, value);
        var category = RedactionCases.CategoryOf(c).ToString().ToLowerInvariant();
        var messages = await McpRun.RunAsync(insights, services.Redactor,
            McpRun.InitializeWith("2025-06-18"), McpRun.Initialized, McpRun.Call("c", "get_hardware", "{\"category\":\"" + category + "\"}"));
        var result = McpRun.Reply(messages, "c")["result"]!;
        Assert.NotEqual(true, (bool?)result["isError"]);
        return result["structuredContent"]?.ToJsonString() ?? result.ToJsonString();
    }

    private static async Task<RedactionVerdict> McpGetVerdictAsync(RedactionCase c)
    {
        Task<string> Page(string? value, bool redact) => GetHardwarePageAsync(c, value, redact);

        return RedactionCases.Verdict(c.Probe,
            await Page(null, false), await Page(null, true),
            await Page(RedactionCases.NeutralValue, false), await Page(RedactionCases.NeutralValue, true));
    }

    public static IEnumerable<object[]> Names => RedactionCases.Names;

    [Fact]
    public void The_table_has_an_exception_note_for_every_row_where_the_outputs_differ_and_for_no_other()
    {
        foreach (var c in RedactionCases.All)
        {
            Assert.True(c.McpGet == c.Json, c.Name + ": get_hardware must hide what the report hides"); // no exception is allowed for this route
            var agree = c.Shown.Distinct().Count() <= 1;
            Assert.True(agree == (c.Exception is null), c.Name + (agree ? ": has an exception note but the outputs agree" : ": the outputs differ and no exception says why"));
        }

        // the known limit stays in the table, not silently dropped
        Assert.Contains(RedactionCases.All, c => c.Exception is not null && c.Mcp == RedactionVerdict.Kept && c.Json == RedactionVerdict.Hidden);
        Assert.Contains(RedactionCases.All, c => c.Owner == SerialOwner.Storage);
        Assert.Contains(RedactionCases.All, c => c.Owner == SerialOwner.Monitor);
    }

    [Fact]
    public void The_table_covers_the_six_whole_value_fields_and_the_synthetic_cases_of_the_task()
    {
        Assert.Equal(
            [RedactionCases.BoardProduct, RedactionCases.ChassisVersion, RedactionCases.MemoryPart, RedactionCases.Family, RedactionCases.Sku, RedactionCases.Version],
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

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_MCP_get_hardware_of_one_category_does_what_the_table_says(string name)
    {
        var c = RedactionCases.Get(name);
        Assert.Equal(c.McpGet, await McpGetVerdictAsync(c));
    }

    /// <summary>
    /// The four cases of the Opus inspection: get_hardware asked for one category answers with that category only, so the serial of another
    /// category is not in the tree it hides. The page itself has the value once (the serial is not in it), and the redacted page has it no more.
    /// </summary>
    [Theory]
    [InlineData("storage serial with digits inside the product")]
    [InlineData("letters-only serial as the whole product, memory owner")]
    [InlineData("storage serial of letters only as the whole product")]
    [InlineData("board serial with digits inside the part number in memory.partNumber")]
    public async Task get_hardware_of_one_category_hides_the_serial_of_another_category(string name)
    {
        var c = RedactionCases.Get(name);
        var plain = await GetHardwarePageAsync(c, null, redact: false);
        var hidden = await GetHardwarePageAsync(c, null, redact: true);
        Assert.Equal(1, RedactionCases.Count(plain, c.Probe)); // only the field: the page of one category does not hold the owner's serial
        Assert.Equal(0, RedactionCases.Count(hidden, c.Probe));
        Assert.Equal(RedactionVerdict.Hidden, c.McpGet);
    }

    /// <summary>
    /// The text of the four shape-rule fields, not only whether the serial is in it: the shape rule runs on the cleaned text first and the echo
    /// after, so a word that has the serial inside it ("XZQ7KMXPWRTVX") goes whole. With the two the other way round the echo would cut the
    /// serial out of the word first ("X&lt;redacted&gt;X"), which no shape rule would then see.
    /// </summary>
    [Theory]
    [InlineData("details.system.skuNumber", "Rev XZQ7KMXPWRTVX b", "Rev <redacted> b")]
    [InlineData("details.system.version", "Rev XZQ7KMXPWRTVX b", "Rev <redacted> b")]
    [InlineData("details.system.family", "Rev XZQ7KMXPWRTVX b", "Rev <redacted> b")]
    [InlineData("details.chassis.version", "Rev XZQ7KMXPWRTVX b", "Rev <redacted> b")]
    [InlineData("details.system.skuNumber", "Rev ZQ7KMXPWRTV b", "Rev <redacted> b")]
    [InlineData("details.system.family", "ZQ7-KMXPWRTV (rev 2)", "<redacted> (rev 2)")]
    public void The_four_shape_rule_fields_are_scrubbed_to_this_exact_text(string path, string value, string expected)
    {
        var serials = SerialMatcher.FromSerials(["ZQ7KMXPWRTV"]);
        Assert.Equal(expected, serials.ScrubField(path, value, SimpleRedactor.Placeholder));
        Assert.Equal(expected, serials.ScrubField(path, value, value, SimpleRedactor.Placeholder));
    }

    [Theory]
    [InlineData("system.skuNumber", "serial with digits inside the text in system.skuNumber")]
    [InlineData("system.version", "serial with digits inside the text in system.version")]
    [InlineData("system.family", "serial with digits inside the text in system.family")]
    [InlineData("chassis.version", "serial with digits inside the text in chassis.version")]
    public async Task The_report_JSON_has_this_exact_text_in_the_four_shape_rule_fields(string field, string caseName)
    {
        var c = RedactionCases.Get(caseName);
        var (builder, document) = await BuildAsync();
        var json = builder.RenderJson(With(document, c, "Rev XZQ7KMXPWRTVX b"), redact: true);
        // a measured value is { "value": ..., "status": ... }; a plain record is not wrapped
        static JsonNode Step(JsonNode parent, string key)
        {
            var child = parent[key];
            Assert.NotNull(child);
            return child is JsonObject o && o.ContainsKey("status") && o.ContainsKey("value") ? o["value"]! : child;
        }

        var parts = field.Split('.');
        var node = Step(Step(Step(Step(json["hardware"]!, "board"), "details"), parts[0]), parts[1]);
        Assert.Equal("Rev <redacted> b", (string?)node);
    }

    /// <summary>
    /// get_hardware reads these categories to learn the serials (SerialMatcher.HardwareSerialCategories). A model field named SerialNumber or
    /// UniqueId in a category that is not in the list would be a serial that get_hardware of another category does not know: this fails then.
    /// </summary>
    [Fact]
    public void The_categories_read_for_serials_are_all_the_hardware_categories_that_have_a_serial_field()
    {
        var byProperty = new Dictionary<string, HardwareCategory>(StringComparer.OrdinalIgnoreCase)
        {
            ["board"] = HardwareCategory.Board,
            ["memory"] = HardwareCategory.Memory,
            ["storage"] = HardwareCategory.Storage,
            ["displays"] = HardwareCategory.Display,
        };
        var withSerial = ReportFieldWalker.StringPaths(typeof(HardwareInfo))
            .Where(path => path.EndsWith(".serialNumber", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".uniqueId", StringComparison.OrdinalIgnoreCase)
                || path.Equals("serialNumber", StringComparison.OrdinalIgnoreCase))
            .Select(path => path.Split('.')[0].TrimEnd('[', ']'))
            .Distinct()
            .ToArray();
        Assert.NotEmpty(withSerial);
        foreach (var property in withSerial)
        {
            Assert.True(byProperty.TryGetValue(property, out var category) && SerialMatcher.HardwareSerialCategories.Contains(category),
                property + " has a serial field and get_hardware does not read it for the serials of the other categories");
        }

        Assert.Equal(SerialMatcher.HardwareSerialCategories.Order(), byProperty.Values.Where(v => withSerial.Any(w => byProperty[w] == v)).Order());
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

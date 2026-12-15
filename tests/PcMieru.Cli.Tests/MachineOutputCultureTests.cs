using System.Globalization;
using System.Text.Json.Nodes;

namespace PcMieru.Cli.Tests;

/// <summary>
/// 0.8.0 unit 0-E: what a program reads (the MCP tools' JSON, the JSON of the CLI) never changes with the region of the PC, and its numbers never change with the language of the screen.
/// The human-readable lines of the CLI follow the language but not the region (the CLI never used CurrentCulture). Run under cultures whose decimal comma and digit dots would show at once.
/// </summary>
public class MachineOutputCultureTests
{
    private static readonly string[] Regions = ["de-DE", "fr-FR", "ru-RU", "ja-JP"];

    private static readonly Language[] Languages = [Language.En, Language.Ja, Language.Qps];

    public static TheoryData<string, string> Tools => new()
    {
        { "get_system_summary", "{}" },
        { "list_processes", """{"top":3}""" },
        { "get_hardware", "{}" },
        { "get_storage_health", "{}" },
        { "get_report", """{"duration":0}""" },
    };

    public static TheoryData<string> JsonCommands => new() { "hw", "health", "ps" };

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task The_MCP_answer_does_not_change_with_the_region_and_keeps_its_numbers_in_every_language(string tool, string arguments)
    {
        string? englishNumbers = null;
        foreach (var language in Languages)
        {
            var baseline = await Under(CultureInfo.InvariantCulture, language, () => Tool(tool, arguments));
            foreach (var region in Regions)
            {
                Assert.Equal(baseline, await Under(CultureInfo.GetCultureInfo(region), language, () => Tool(tool, arguments)));
            }

            englishNumbers ??= Numbers(baseline);
            Assert.Equal(englishNumbers, Numbers(baseline));
        }
    }

    [Theory]
    [MemberData(nameof(JsonCommands))]
    public async Task The_CLI_json_does_not_change_with_the_region_or_the_language(string command)
    {
        string[] args = command == "ps" ? ["ps", "--json", "--sort", "name", "--top", "100"] : [command, "--json"];
        var english = await Under(CultureInfo.InvariantCulture, Language.En, () => Cli(args, Language.En));
        foreach (var language in Languages)
        {
            Assert.Equal(english, await Under(CultureInfo.InvariantCulture, language, () => Cli(args, language)));
            foreach (var region in Regions)
            {
                Assert.Equal(english, await Under(CultureInfo.GetCultureInfo(region), language, () => Cli(args, language)));
            }
        }
    }

    [Theory]
    [InlineData("hw", "cpu")]
    [InlineData("ps", "--top", "4")]
    public async Task The_CLI_text_follows_the_language_but_not_the_region(params string[] args)
    {
        foreach (var language in Languages)
        {
            var baseline = await Under(CultureInfo.InvariantCulture, language, () => Cli(args, language));
            foreach (var region in Regions)
            {
                Assert.Equal(baseline, await Under(CultureInfo.GetCultureInfo(region), language, () => Cli(args, language)));
            }
        }
    }

    private static async Task<string> Tool(string tool, string arguments)
    {
        using var services = CliRun.Services(new PcMieruOptions { Redact = true, Clock = static () => new DateTime(2026, 11, 8, 3, 0, 0, DateTimeKind.Utc) });
        var messages = await McpRun.RunAsync(services.Insights, services.Redactor, McpRun.InitializeWith("2025-06-18"), McpRun.Initialized, McpRun.Call("c", tool, arguments));
        var result = McpRun.Reply(messages, "c")["result"]!;
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        return (string)result["content"]![0]!["text"]!;
    }

    private static async Task<string> Cli(string[] args, Language language)
    {
        var result = await CliRun.RunAsync(args, language: language);
        Assert.Equal(0, result.ExitCode);
        return Instants.Replace(result.Out, "<time>");
    }

    /// <summary>The moment a sample was taken is the clock of the run, not a figure under test.</summary>
    private static readonly System.Text.RegularExpressions.Regex Instants = new(@"\d{4}-\d\d-\d\dT[\d:.]+Z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Digits, signs and separators only: the wording of a message may change with the language, the figures may not.</summary>
    private static string Numbers(string text) => new(text.Where(c => !char.IsLetter(c)).ToArray());

    private static async Task<T> Under<T>(CultureInfo culture, Language language, Func<Task<T>> run)
    {
        var before = CultureInfo.CurrentCulture;
        var current = Strings.Current;
        try
        {
            CultureInfo.CurrentCulture = culture;
            Strings.Current = language;
            return await run();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
            Strings.Current = current;
        }
    }
}

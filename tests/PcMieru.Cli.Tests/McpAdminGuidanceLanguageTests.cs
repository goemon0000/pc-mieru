using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;

namespace PcMieru.Cli.Tests;

/// <summary>
/// get_windows_admin_guidance and the languages: the guidance text exists in ja and en only, so the eight other languages (switched on in 0.9.0) are accepted and answered in English.
/// Nothing is translated. Strings.UseProvided narrows the set to ja and en for the test's own flow only, to show what is refused when a language is not switched on.
/// </summary>
public class McpAdminGuidanceLanguageTests
{
    private const string Tool = "get_windows_admin_guidance";

    private static async Task<(bool IsError, string[] Instructions)> AskAsync(string language)
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", Tool, "{\"category\":\"all\",\"language\":\"" + language + "\"}"));
        var result = McpRun.Reply(messages, "guidance")["result"]!;
        if ((bool)result["isError"]!)
        {
            return (true, []);
        }

        var proposals = result["structuredContent"]!["proposals"]!["value"]!.AsArray();
        return (false, [.. proposals.Select(row => (string)row!["instruction"]!)]);
    }

    [Fact]
    public void The_schema_enum_is_the_provided_languages_and_follows_them()
    {
        static string[] Enum(JsonObject schema) => [.. schema["properties"]!["language"]!["enum"]!.AsArray().Select(node => (string)node!)];

        Assert.Equal(["ja", "en", "zh-Hans", "zh-Hant", "ko", "es", "pt-BR", "de", "fr", "ru"], Enum(WindowsAdminGuidanceTool.InputSchema()));
        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.Equal(["ja", "en"], Enum(WindowsAdminGuidanceTool.InputSchema()));
        }
    }

    [Fact]
    public void The_description_says_what_is_accepted_the_default_what_ja_and_the_others_return_and_what_happens_to_a_bad_value()
    {
        // The text is the same before and after the languages are switched on: it points at the listed values instead of counting them.
        foreach (var switchedOn in new[] { false, true })
        {
            using var scope = switchedOn ? Strings.UseProvided(LanguageTags.Real) : null;
            var description = (string)WindowsAdminGuidanceTool.InputSchema()["properties"]!["language"]!["description"]!;
            Assert.Contains("one of the listed values", description, StringComparison.Ordinal);
            Assert.Contains("letter case are ignored", description, StringComparison.Ordinal);
            Assert.Contains("pt_br is read as pt-BR", description, StringComparison.Ordinal);
            Assert.Contains("Default ja when omitted", description, StringComparison.Ordinal);
            Assert.Contains("OS language is not used", description, StringComparison.Ordinal);
            Assert.Contains("Japanese and English only", description, StringComparison.Ordinal);
            Assert.Contains("ja returns Japanese", description, StringComparison.Ordinal);
            Assert.Contains("every other listed tag returns the same English text as en", description, StringComparison.Ordinal);
            Assert.Contains("not listed is refused", description, StringComparison.Ordinal);
            Assert.DoesNotContain("Default Japanese (ja); en for English", description, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task What_the_description_says_holds_the_default_is_ja_and_spacing_case_and_underscore_are_read_and_an_unlisted_value_is_refused()
    {
        var omitted = McpRun.Reply(await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("g", Tool, "{\"category\":\"all\"}")), "g")["result"]!;
        Assert.False((bool)omitted["isError"]!);
        Assert.NotEqual((await AskAsync("en")).Instructions, [.. omitted["structuredContent"]!["proposals"]!["value"]!.AsArray().Select(row => (string)row!["instruction"]!)]);

        Assert.Equal((await AskAsync("ja")).Instructions, (await AskAsync(" JA ")).Instructions);
        Assert.Equal((await AskAsync("en")).Instructions, (await AskAsync("En")).Instructions);
        using (Strings.UseProvided(LanguageTags.Real))
        {
            Assert.Equal((await AskAsync("en")).Instructions, (await AskAsync("pt_br")).Instructions);
        }

        Assert.True((await AskAsync("klingon")).IsError);
        Assert.True((await AskAsync("qps")).IsError);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ko")]
    [InlineData("es")]
    [InlineData("pt-BR")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("ru")]
    public async Task A_language_other_than_ja_is_answered_with_the_english_text_and_refused_when_it_is_not_switched_on(string language)
    {
        var english = await AskAsync("en");
        Assert.False(english.IsError);

        var other = await AskAsync(language);
        Assert.False(other.IsError);
        Assert.Equal(english.Instructions, other.Instructions);
        Assert.Equal(7, other.Instructions.Length);
        Assert.StartsWith("If needed, run this yourself", other.Instructions[0], StringComparison.Ordinal);

        var ja = await AskAsync("ja");
        Assert.NotEqual(english.Instructions, ja.Instructions);

        using (Strings.UseProvided([Language.Ja, Language.En]))
        {
            Assert.True((await AskAsync(language)).IsError);
        }
    }
}

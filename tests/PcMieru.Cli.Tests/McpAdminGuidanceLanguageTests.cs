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

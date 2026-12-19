using PcMieru.TestSupport;

namespace PcMieru.Cli.Tests;

/// <summary>
/// The ten languages and the pseudo-locale as the command line and the MCP server see them. 0.9.0 switches on all ten, so each can be asked for by name (and qps, for looking at a screen);
/// anything else is refused with a reason rather than quietly turned into English. Strings.UseProvided narrows the set to ja and en for a test's own flow only, to keep what a language that
/// is not switched on gets ("not available yet") under test.
/// </summary>
public class CliLanguageTests
{
    private static IEnumerable<StringEntry> AllCliEntries()
    {
        _ = CliApp.Commands;
        return CliStrings.All.Concat(CliApp.Commands.SelectMany(c => c.Texts)).ToArray();
    }

    [Fact]
    public void Every_cli_text_can_be_asked_for_in_every_language_without_a_failure_or_a_bracketed_key()
    {
        Assert.True(LanguageSweep.AllKeysAllLanguages(AllCliEntries()) > 50);
    }

    [Fact]
    public void With_the_pseudo_locale_current_every_cli_text_comes_out_pseudo()
    {
        LanguageSweep.CurrentPseudoLocaleAnswersEveryKey(AllCliEntries());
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
    [InlineData("DE")]
    [InlineData("pt_br")]
    public async Task A_language_that_is_not_provided_yet_is_refused_with_a_reason_and_the_exit_code_of_a_bad_argument(string value)
    {
        var before = Strings.Current;
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        try
        {
            var split = await CliRun.RunAsync(["--lang", value, "version"]);
            var joined = await CliRun.RunAsync([$"--lang={value}", "version"]);
            foreach (var r in new[] { split, joined })
            {
                Assert.Equal(2, r.ExitCode);
                Assert.Equal(string.Empty, r.Out);
                Assert.Contains("not available yet", r.Err, StringComparison.Ordinal);
                Assert.Contains("まだ提供されていません", r.Err, StringComparison.Ordinal);
                Assert.Contains("option '--lang'", r.Err, StringComparison.Ordinal);
            }
        }
        finally
        {
            Strings.Current = before;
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
    [InlineData("DE")]
    [InlineData("pt_br")]
    public async Task A_language_that_is_switched_on_is_accepted_by_name_in_both_spellings_of_the_option(string value)
    {
        var before = Strings.Current;
        try
        {
            var split = await CliRun.RunAsync(["--lang", value, "version"]);
            var joined = await CliRun.RunAsync([$"--lang={value}", "version"]);
            foreach (var r in new[] { split, joined })
            {
                Assert.Equal(0, r.ExitCode);
                Assert.Equal(string.Empty, r.Err);
                Assert.DoesNotContain("not available yet", r.Err, StringComparison.Ordinal);
            }
        }
        finally
        {
            Strings.Current = before;
        }
    }

    [Theory]
    [InlineData("klingon")]
    [InlineData("ja-JP")]
    [InlineData("")]
    [InlineData("0")]
    public async Task A_word_that_is_no_language_is_refused_as_before_and_the_reason_lists_the_ten_tags(string value)
    {
        var r = await CliRun.RunAsync(["--lang", value, "version"]);

        Assert.Equal(2, r.ExitCode);
        Assert.Equal(string.Empty, r.Out);
        Assert.Contains("option '--lang' must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru", r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ja_and_en_are_accepted_in_any_case_and_the_pseudo_locale_for_looking_at_a_screen()
    {
        var before = Strings.Current;
        try
        {
            var ja = await CliRun.RunAsync(["--lang", "JA", "--help"]);
            var en = await CliRun.RunAsync(["--lang=En", "--help"]);
            Assert.Equal(0, ja.ExitCode);
            Assert.Equal(0, en.ExitCode);
            Assert.Contains("使い方", ja.Out, StringComparison.Ordinal);
            Assert.Contains("Usage", en.Out, StringComparison.Ordinal);

            foreach (var spelling in new[] { "qps", "qps-ploc", "QPS-PLOC" })
            {
                var qps = await CliRun.RunAsync(["--lang", spelling, "--help"]);
                Assert.Equal(0, qps.ExitCode);
                Assert.Equal(string.Empty, qps.Err);
                Assert.Contains(PseudoLocale.Convert(Strings.Get("cli.help.ps", Language.En)), qps.Out, StringComparison.Ordinal);
                Assert.DoesNotContain("List processes", qps.Out, StringComparison.Ordinal);
            }
        }
        finally
        {
            Strings.Current = before;
        }
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ko")]
    [InlineData("es")]
    [InlineData("pt-BR")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("ru")]
    public void The_help_names_every_language_that_lang_accepts_in_the_globals_line_of_every_language(string tag)
    {
        // "--lang ja|en" was left in the help after the other eight languages were switched on: the list there must be the list --lang accepts.
        foreach (var language in new[] { "ja", "en", "de", "fr", "ru", "ko", "zh-Hans" })
        {
            Strings.CheckSelectable(language, allowPseudo: false, out var chosen);
            var line = Strings.Get("cli.help.globals", chosen);
            Assert.Contains("--lang ja|en|zh-Hans|zh-Hant|ko|es|pt-BR|de|fr|ru", line);
            Assert.Contains(tag, line);
            Assert.Null(Strings.CheckSelectable(tag, allowPseudo: false, out _));
        }
    }

    [Fact]
    public async Task The_mcp_schema_offers_only_the_provided_languages_all_ten()
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Initialized, McpRun.Request("t", "tools/list"));

        var tool = McpRun.Reply(messages, "t")["result"]!["tools"]!.AsArray().Single(t => (string?)t!["name"] == "get_windows_admin_guidance")!;
        var language = tool["inputSchema"]!["properties"]!["language"]!;
        Assert.Equal(["ja", "en", "zh-Hans", "zh-Hant", "ko", "es", "pt-BR", "de", "fr", "ru"], language["enum"]!.AsArray().Select(n => (string)n!).ToArray());
        Assert.Equal("ja", (string?)language["default"]);
    }

    [Theory]
    [InlineData("""{"language":"de"}""")]
    [InlineData("""{"language":"zh-Hans"}""")]
    [InlineData("""{"language":"FR"}""")]
    public async Task The_mcp_tool_accepts_every_language_that_is_switched_on_in_any_case(string arguments)
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", "get_windows_admin_guidance", arguments));

        Assert.False((bool)McpRun.Reply(messages, "guidance")["result"]!["isError"]!);
    }

    [Theory]
    [InlineData("""{"language":"de"}""")]
    [InlineData("""{"language":"zh-Hans"}""")]
    [InlineData("""{"language":"FR"}""")]
    public async Task The_mcp_tool_refuses_a_language_that_is_not_switched_on_and_never_echoes_what_was_typed_when_only_ja_and_en_are_provided(string arguments)
    {
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", "get_windows_admin_guidance", arguments));
        var result = McpRun.Reply(messages, "guidance")["result"]!;

        Assert.True((bool)result["isError"]!);
        Assert.Null(result["structuredContent"]);
        Assert.DoesNotContain("\"FR\"", result.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"language":"qps"}""")]
    [InlineData("""{"language":"qps-ploc"}""")]
    [InlineData("""{"language":"klingon DO NOT ECHO THIS"}""")]
    [InlineData("""{"language":"ja-JP"}""")]
    public async Task The_mcp_tool_refuses_a_word_that_is_no_provided_language_and_never_echoes_what_was_typed(string arguments)
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", "get_windows_admin_guidance", arguments));
        var result = McpRun.Reply(messages, "guidance")["result"]!;

        Assert.True((bool)result["isError"]!);
        Assert.Null(result["structuredContent"]);
        var text = result.ToJsonString();
        Assert.DoesNotContain("DO NOT ECHO THIS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("klingon", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"FR\"", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"language":"qps"}""", "must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru")]
    [InlineData("""{"language":"qps-ploc"}""", "must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru")]
    [InlineData("""{"language":"klingon"}""", "must be ja or en or zh-Hans or zh-Hant or ko or es or pt-BR or de or fr or ru")]
    public async Task The_mcp_refusal_says_must_be_and_lists_the_ten_tags_for_everything_that_is_no_provided_language_qps_included(string arguments, string reason)
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", "get_windows_admin_guidance", arguments));
        var result = McpRun.Reply(messages, "guidance")["result"]!;

        Assert.True((bool)result["isError"]!);
        Assert.Contains(reason, (string?)result["content"]![0]!["text"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"language":"de"}""", "'de' is not available yet (この言語はまだ提供されていません); use ja or en")]
    [InlineData("""{"language":"pt_br"}""", "'pt-BR' is not available yet (この言語はまだ提供されていません); use ja or en")]
    [InlineData("""{"language":"qps"}""", "must be ja or en")]
    [InlineData("""{"language":"klingon"}""", "must be ja or en")]
    public async Task The_mcp_refusal_says_not_available_yet_for_a_language_that_is_not_switched_on_and_must_be_for_everything_else(string arguments, string reason)
    {
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", "get_windows_admin_guidance", arguments));
        var result = McpRun.Reply(messages, "guidance")["result"]!;

        Assert.True((bool)result["isError"]!);
        Assert.Contains(reason, (string?)result["content"]![0]!["text"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"category":"systemFiles","language":"JA"}""")]
    [InlineData("""{"category":"systemFiles","language":" ja "}""")]
    [InlineData("""{"category":"systemFiles","language":"En"}""")]
    public async Task The_mcp_tool_takes_ja_and_en_in_any_case_and_trimmed_which_0_7_9_refused(string arguments)
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", "get_windows_admin_guidance", arguments));

        Assert.False((bool)McpRun.Reply(messages, "guidance")["result"]!["isError"]!);
    }

    [Theory]
    [InlineData("de", "'de'")]
    [InlineData("DE", "'de'")]
    [InlineData("pt_br", "'pt-BR'")]
    [InlineData("zh-hans", "'zh-Hans'")]
    public async Task The_command_line_refusal_keeps_its_exact_words_and_names_the_language_by_its_tag(string typed, string tag)
    {
        using var narrowed = Strings.UseProvided([Language.Ja, Language.En]);
        var r = await CliRun.RunAsync(["--lang", typed, "version"]);

        Assert.Equal(2, r.ExitCode);
        Assert.Contains(tag + " is not available yet (この言語はまだ提供されていません); use ja or en", r.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ja", "管理者として開いたターミナルでご自身で実行してください。")]
    [InlineData("en", "run this yourself in a terminal opened as administrator.")]
    public async Task The_mcp_tool_still_answers_in_ja_and_en(string language, string expectedPhrase)
    {
        var messages = await McpRun.RunAsync(
            McpRun.Initialize,
            McpRun.Call("guidance", "get_windows_admin_guidance", """{"category":"systemFiles","language":"%LANG%"}""".Replace("%LANG%", language, StringComparison.Ordinal)));
        var result = McpRun.Reply(messages, "guidance")["result"]!;

        Assert.False((bool)result["isError"]!);
        var rows = result["structuredContent"]!["proposals"]!["value"]!.AsArray();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains(expectedPhrase, (string?)row!["instruction"], StringComparison.Ordinal));
    }
}

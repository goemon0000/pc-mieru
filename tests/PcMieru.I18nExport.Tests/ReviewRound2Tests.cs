using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

/// <summary>
/// What the Opus review of the translation tooling left over before the 0.9.0 translations start: an export that must not land on a translation (M1, L5), invisible characters (M2),
/// the way <c>_lang</c> is compared (L1), the option values of the command line help (L2), the guard on the English plural keys (A1), the English a form is hashed against (A2) and
/// the key that is never exported (A5). Each test is pinned by a mutation (the check removed makes it red).
/// </summary>
public class ReviewRound2Tests
{
    private const string Plain = "zz.i18ntool.r2.plain";
    private const string Globals = "zz.i18ntool.r2.globals";
    private const string GlobalsEn = "Global: --lang ja|en  display language   -h/--help  help";

    private static readonly SourceCatalog Own = new(
    [
        new StringEntry(Plain, "こんにちは", "Hello"),
        new StringEntry(Globals, "共通: --lang ja|en  表示言語   -h/--help  ヘルプ", GlobalsEn),
    ]);

    private static IReadOnlyList<Finding> Eval(string key, string text, Language language = Language.De) =>
        EntryCheck.Evaluate(Own, language, key, text, TranslationOverlay.SourceHash(Own.EnglishOf(key) ?? "?"), strict: false);

    /// <summary>A string of the given code points (written as numbers so the source holds no invisible characters).</summary>
    private static string Cp(params int[] codePoints) => string.Concat(codePoints.Select(char.ConvertFromUtf32));

    // ---- M1: --out must not land on a translation --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Export_will_not_write_over_the_translation_file_of_another_language_in_the_folder()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        dir.Write("fr", Fixture.File("fr", (Fixture.Hello, "Bonjour")));
        var before = File.ReadAllBytes(dir.FileOf("fr"));

        foreach (var target in new[] { dir.FileOf("fr"), Path.Combine(dir.Path, "sub", "..", "FR.JSON"), Path.Combine(dir.Path, "pt-BR.json") })
        {
            var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", target);
            Assert.Equal(2, result.Exit);
            Assert.Contains("another language", result.Err, StringComparison.Ordinal);
            Assert.Contains("別の言語", result.Err, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("fr")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "pt-BR.json")));
    }

    private const string NotATicket = "not an unfilled work order";

    /// <summary>A scratch folder outside the i18n folder, deleted with the test.</summary>
    private static string Elsewhere()
    {
        var elsewhere = Path.Combine(Path.GetTempPath(), "pcm-i18n-r2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(elsewhere);
        return elsewhere;
    }

    [Fact]
    public void Export_replaces_an_existing_file_only_when_it_is_an_unfilled_work_order()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        var elsewhere = Elsewhere();
        try
        {
            var ticket = Fixture.Run("export", "de", "--dir", dir.Path).Out;

            // the same ticket with one answer filled in under each name the importer accepts
            var filled = new List<string>();
            foreach (var name in new[] { "t", "text", "translation" })
            {
                var node = JsonNode.Parse(ticket)!;
                node["entries"]![0]![name] = "Hallo";
                filled.Add(node.ToJsonString());
            }

            var refused = new Dictionary<string, string>
            {
                ["translation.json"] = Fixture.File("fr", (Fixture.Hello, "Bonjour")),
                ["answer.json"] = "{ \"entries\": { \"" + Fixture.Hello + "\": \"Hallo\" } }",
                ["notes.json"] = "not json at all",
                ["empty.json"] = string.Empty,
                ["cut.json"] = ticket[..(ticket.Length / 2)],
                ["array.json"] = "[]",
                ["other-format.json"] = "{ \"format\": \"something-else/1\", \"entries\": [] }",
                ["no-format.json"] = "{ \"entries\": [] }",
                ["no-entries.json"] = "{ \"format\": \"pc-mieru-i18n-export/1\" }",
                ["entries-not-a-list.json"] = "{ \"format\": \"pc-mieru-i18n-export/1\", \"entries\": { \"a\": \"b\" } }",
                ["entry-not-an-object.json"] = "{ \"format\": \"pc-mieru-i18n-export/1\", \"entries\": [ \"a\" ] }",
                ["filled-t.json"] = filled[0],
                ["filled-text.json"] = filled[1],
                ["filled-translation.json"] = filled[2],
            };
            foreach (var (file, content) in refused)
            {
                var path = Path.Combine(elsewhere, file);
                File.WriteAllText(path, content);
                var before = File.ReadAllBytes(path);
                var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", path);
                Assert.True(result.Exit == 2, file + " was not refused: " + result.Err);
                Assert.Contains(NotATicket, result.Err, StringComparison.Ordinal);
                Assert.Contains("未記入の作業指示書", result.Err, StringComparison.Ordinal);
                Assert.Equal(before, File.ReadAllBytes(path));
            }

            // a file too big to judge (a valid ticket after more padding than the app reads) is refused, not read
            var big = Path.Combine(elsewhere, "big.json");
            using (var stream = File.Create(big))
            {
                // a valid, unfilled ticket followed by white space: it parses, so only the size keeps it from being replaced
                var head = Encoding.UTF8.GetBytes(ticket);
                stream.Write(head);
                var padding = new byte[1024 * 1024];
                Array.Fill(padding, (byte)' ');
                while (stream.Length <= I18nCli.MaxInputBytes)
                {
                    stream.Write(padding, 0, (int)Math.Min(padding.Length, I18nCli.MaxInputBytes + 1 - stream.Length));
                }
            }

            Assert.Equal(2, Fixture.Run("export", "de", "--dir", dir.Path, "--out", big).Exit);
            Assert.Equal(I18nCli.MaxInputBytes + 1, new FileInfo(big).Length);

            // its own earlier output, again and again (the translation already in the folder shows up as "existing": { t, src } inside an entry, which is no answer), also with a BOM
            var order = Path.Combine(elsewhere, "todo.json");
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", order).Exit);
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", order).Exit);
            Assert.Equal(ticket, File.ReadAllText(order));
            File.WriteAllText(order, ticket, new UTF8Encoding(true));
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", order).Exit);

            // a file that is not there yet, and a <tag>.json outside the i18n folder that is no translation: just files
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(elsewhere, "new.json")).Exit);
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(elsewhere, "fr.json")).Exit);
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public void Export_refuses_a_folder_as_the_output()
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        var elsewhere = Elsewhere();
        try
        {
            var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", elsewhere);
            Assert.Equal(2, result.Exit);
            Assert.Contains("is a folder", result.Err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    // ---- M1: the same file reached by another path (junction, \\localhost\C$, \\?\) -------------------------------------------------------------------------------------

    private static bool TryMakeJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        process!.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 && Directory.Exists(link);
    }

    [Fact]
    public void Export_will_not_write_into_the_translation_folder_through_a_junction()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        dir.Write("fr", Fixture.File("fr", (Fixture.Hello, "Bonjour")));
        var elsewhere = Elsewhere();
        var link = Path.Combine(elsewhere, "link");
        try
        {
            Assert.True(TryMakeJunction(link, dir.Path), "mklink /J failed");
            var before = File.ReadAllBytes(dir.FileOf("fr"));

            // one that exists (the content rule alone refuses it) and one that does not (only the name rule sees it)
            var existing = Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(link, "fr.json"));
            Assert.Equal(2, existing.Exit);
            Assert.Equal(before, File.ReadAllBytes(dir.FileOf("fr")));

            var missing = Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(link, "pt-BR.json"));
            Assert.Equal(2, missing.Exit);
            Assert.Contains("another language", missing.Err, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(dir.Path, "pt-BR.json")));

            // the language's own file by the junction, and the junction itself as the file
            Assert.Equal(2, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(link, "de.json")).Exit);
            Assert.Equal(2, Fixture.Run("export", "de", "--dir", dir.Path, "--out", link).Exit);

            // a file next to it is still fine
            Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(link, "todo.json")).Exit);
        }
        finally
        {
            Directory.Delete(link);   // the junction only, not what it points at
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public void Export_will_not_write_into_the_translation_folder_through_the_local_admin_share_or_a_device_path()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")));
        dir.Write("fr", Fixture.File("fr", (Fixture.Hello, "Bonjour")));
        var before = File.ReadAllBytes(dir.FileOf("fr"));
        var root = Path.GetPathRoot(dir.Path)!;
        var rest = dir.Path[root.Length..];

        // \\localhost\C$\... and \\127.0.0.1\C$\... name the same folder as C:\... (the share need not exist: the name is judged first)
        foreach (var host in new[] { "localhost", "LOCALHOST", "127.0.0.1", Environment.MachineName })
        {
            var share = @"\\" + host + @"\" + root[0] + "$" + @"\" + rest;
            Assert.Equal(2, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(share, "fr.json")).Exit);
            var missing = Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(share, "pt-BR.json"));
            Assert.Equal(2, missing.Exit);
            Assert.Contains("another language", missing.Err, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(dir.Path, "pt-BR.json")));
        }

        // \\?\C:\... and \\.\C:\... are device paths: refused whatever they point at
        foreach (var prefix in new[] { @"\\?\", @"\\.\" })
        {
            var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", prefix + Path.Combine(dir.Path, "fr.json"));
            Assert.Equal(2, result.Exit);
            Assert.Contains("reserved Windows device name", result.Err, StringComparison.Ordinal);
            Assert.Contains("予約済み", result.Err, StringComparison.Ordinal);
            Assert.Equal(string.Empty, result.Out);
        }

        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("fr")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "pt-BR.json")));
    }

    // ---- L5: reserved device names ------------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("NUL")]
    [InlineData("con")]
    [InlineData("COM1")]
    [InlineData("lpt3.json")]
    [InlineData("Aux.txt")]
    [InlineData("NUL:")]
    [InlineData("COM1:")]
    [InlineData("con.")]
    [InlineData("nul .json")]
    [InlineData("COM\u00B9")]
    [InlineData("lpt\u00B2.json")]
    [InlineData("LPT\u00B3:")]
    [InlineData(@"\\.\NUL")]
    [InlineData(@"\\.\pipe\x")]
    [InlineData(@"\\.\C:\x.json")]
    [InlineData(@"\\?\C:\x.json")]
    [InlineData(@"\\?\UNC\localhost\C$\x.json")]
    public void A_reserved_windows_device_name_is_refused_as_an_output_with_a_clear_message(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDir();
        var result = Fixture.Run("export", "de", "--dir", dir.Path, "--out", name);
        Assert.Equal(2, result.Exit);
        Assert.Contains("reserved Windows device name", result.Err, StringComparison.Ordinal);
        Assert.Contains("予約済み", result.Err, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Out);

        // a name that only starts like one is a file name
        Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(dir.Path, "console.json")).Exit);
        Assert.Equal(0, Fixture.Run("export", "de", "--dir", dir.Path, "--out", Path.Combine(dir.Path, "com10.json")).Exit);
    }

    // ---- M2: invisible characters -------------------------------------------------------------------------------------------------------------------------------------------

    public static TheoryData<int> MoreHidden() =>
    [
        0x061C, 0x007F, 0x0080, 0x0085, 0x008D, 0x009F, 0x2028, 0x2029, 0xFEFF,
    ];

    [Theory]
    [MemberData(nameof(MoreHidden))]
    public void An_arabic_letter_mark_del_a_c1_control_a_line_separator_and_a_byte_order_mark_are_errors(int code)
    {
        var finding = Assert.Single(Eval(Plain, "Hallo" + (char)code + "Welt"));
        Assert.Equal((Severity.Error, "control"), (finding.Severity, finding.Code));
        Assert.Contains("U+" + code.ToString("X4"), finding.Message, StringComparison.Ordinal);
        Assert.True(EntryCheck.IsHidden((char)code));
    }

    public static TheoryData<int> InvisibleWithoutAWidth() =>
    [
        0x200B,                                              // zero width space
        0x2060, 0x2061, 0x2062, 0x2063, 0x2064,              // word joiner and the invisible operators
        0x206A, 0x206B, 0x206C, 0x206D, 0x206E, 0x206F,      // deprecated format characters
        0x180E,                                              // Mongolian vowel separator
        0xFFF9, 0xFFFA, 0xFFFB,                              // interlinear annotation
        0x115F, 0x1160, 0x3164, 0xFFA0,                      // Hangul fillers
        0xE0000, 0xE0001, 0xE0020, 0xE0041, 0xE007F,        // tag characters (outside the BMP: two UTF-16 characters)
    ];

    [Theory]
    [MemberData(nameof(InvisibleWithoutAWidth))]
    public void A_zero_width_space_a_filler_an_interlinear_mark_or_a_tag_character_is_an_error(int code)
    {
        var finding = Assert.Single(Eval(Plain, "Hallo" + char.ConvertFromUtf32(code) + "Welt"));
        Assert.Equal((Severity.Error, "control"), (finding.Severity, finding.Code));
        Assert.Contains("U+" + code.ToString("X4"), finding.Message, StringComparison.Ordinal);
        Assert.True(EntryCheck.IsHidden(code));

        // and the English may have it (a name that has to carry it): then the translation may too
        var catalog = new SourceCatalog([new StringEntry("zz.i18ntool.r2.carries" + code.ToString("X"), "あ", "A" + char.ConvertFromUtf32(code) + "B")]);
        var english = "A" + char.ConvertFromUtf32(code) + "B";
        Assert.Empty(EntryCheck.Evaluate(catalog, Language.De, "zz.i18ntool.r2.carries" + code.ToString("X"), "C" + char.ConvertFromUtf32(code) + "D", TranslationOverlay.SourceHash(english), strict: false));
    }

    [Fact]
    public void An_unpaired_surrogate_is_an_error_and_does_not_stop_the_scan()
    {
        // built from numbers, not InlineData: a lone surrogate does not survive the test runner's serialization of the arguments
        string High = ((char)0xD800).ToString(), Low = ((char)0xDC00).ToString(), Face = Cp(0x1F600);
        var texts = new[]
        {
            "Hallo" + High + "Welt",           // a high surrogate alone
            "Hallo" + Low + "Welt",            // a low surrogate alone
            "Hallo" + Low + High + "Welt",     // a pair the wrong way round
            "Hallo" + High,                    // a high surrogate at the end
            Low + "Hallo",                     // a low surrogate at the start
            "Hallo" + High + Face + "Welt",    // a lone one in front of a good pair
        };
        foreach (var text in texts)
        {
            var finding = Assert.Single(Eval(Plain, text), f => f.Code == "control");
            Assert.Equal(Severity.Error, finding.Severity);
            Assert.Contains("U+D", finding.Message, StringComparison.Ordinal);
        }

        Assert.True(EntryCheck.IsHidden('\uD800'));
        Assert.True(EntryCheck.IsHidden(0xDFFF));
        Assert.Equal("U+D83D", EntryCheck.HiddenCharacters("a" + (char)0xD83D, "a"));
        Assert.Equal(string.Empty, EntryCheck.HiddenCharacters("a" + (char)0xD83D, "a" + (char)0xD83D));   // the English has it: allowed like any other
    }

    [Fact]
    public void An_unpaired_surrogate_is_named_as_a_broken_character_not_as_an_invisible_one()
    {
        var lone = Assert.Single(Eval(Plain, "Hallo" + (char)0xD83D), f => f.Code == "control");
        Assert.Contains("unpaired UTF-16 surrogate (U+D83D)", lone.Message, StringComparison.Ordinal);
        Assert.Contains("broken", lone.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("invisible", lone.Message, StringComparison.Ordinal);

        // next to a real invisible character, each is described as what it is
        var both = Assert.Single(Eval(Plain, "Hallo" + Cp(0x200B) + (char)0xDC00), f => f.Code == "control");
        Assert.Contains("U+200B", both.Message, StringComparison.Ordinal);
        Assert.Contains("invisible", both.Message, StringComparison.Ordinal);
        Assert.Contains("unpaired UTF-16 surrogate (U+DC00)", both.Message, StringComparison.Ordinal);

        // a plain invisible character keeps its own wording
        var zero = Assert.Single(Eval(Plain, "Hallo" + Cp(0x200B)), f => f.Code == "control");
        Assert.DoesNotContain("surrogate", zero.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_hidden_character_after_an_emoji_is_still_found_and_the_emoji_itself_is_fine()
    {
        // surrogate pairs are one character each: a pair, a joined family, a flag, a variation selector and a joiner are all allowed
        var grinning = Cp(0x1F600);
        var family = Cp(0x1F468, 0x200D, 0x1F469, 0x200D, 0x1F467);
        var flag = Cp(0x1F1E9, 0x1F1EA);
        var heart = Cp(0x2764, 0xFE0F);
        foreach (var emoji in new[] { grinning, family, flag, heart, Cp(0xFE00, 0x20, 0xFE0E) })
        {
            Assert.DoesNotContain(Eval(Plain, "Hallo " + emoji + " Welt"), f => f.Code == "control");
        }

        var finding = Assert.Single(Eval(Plain, "Hallo " + grinning + " " + Cp(0x200B) + " Welt"), f => f.Code == "control");
        Assert.Contains("U+200B", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("U+1F600", finding.Message, StringComparison.Ordinal);
        Assert.Contains("U+E0041", Assert.Single(Eval(Plain, "Hallo " + grinning + " " + Cp(0xE0041) + " Welt"), f => f.Code == "control").Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0xFE00)]   // variation selectors
    [InlineData(0xFE0F)]
    [InlineData(0x1F600)]  // an emoji
    [InlineData(0x2764)]
    public void Variation_selectors_and_emoji_are_not_hidden(int code) => Assert.False(EntryCheck.IsHidden(code));

    [Theory]
    [InlineData(0x200D)]   // zero width joiner
    [InlineData(0x200C)]   // zero width non-joiner
    [InlineData(0x00A0)]   // no-break space
    [InlineData(0x3000)]   // ideographic space
    [InlineData(0x00AD)]   // soft hyphen
    [InlineData(0x0020)]
    [InlineData(0x00A1)]   // the first character after the C1 block
    public void The_joiners_and_the_visible_spaces_stay_allowed(int code)
    {
        Assert.Empty(Eval(Plain, "Hallo" + (char)code + "Welt"));
        Assert.False(EntryCheck.IsHidden((char)code));
    }

    [Fact]
    public void A_hidden_character_the_english_itself_has_is_still_allowed_and_one_in_a_key_is_an_error()
    {
        var catalog = new SourceCatalog([new StringEntry("zz.i18ntool.r2.bom", "あ", "A" + (char)0xFEFF + "B")]);
        var english = "A" + (char)0xFEFF + "B";
        Assert.Empty(EntryCheck.Evaluate(catalog, Language.De, "zz.i18ntool.r2.bom", "C" + (char)0xFEFF + "D", TranslationOverlay.SourceHash(english), strict: false));
        Assert.Equal("control", Assert.Single(EntryCheck.Evaluate(Own, Language.De, Plain + (char)0x061C, "Hallo", "x", strict: false)).Code);
    }

    // ---- L1: _lang is compared the way the app reads it ----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("de", "DE")]
    [InlineData("de", " de ")]
    [InlineData("pt-BR", "pt_br")]
    [InlineData("zh-Hans", "ZH-HANS")]
    public void A_lang_the_app_reads_as_this_language_is_not_a_finding(string tag, string written)
    {
        using var dir = new TempDir();
        var content = Fixture.File(tag, (Fixture.Hello, "Hallo")).Replace("\"_lang\": \"" + tag + "\"", "\"_lang\": \"" + written + "\"", StringComparison.Ordinal);
        Assert.Contains("\"" + written + "\"", content, StringComparison.Ordinal);
        dir.Write(tag, content);

        var validate = Fixture.Run("validate", tag, "--dir", dir.Path);
        Assert.DoesNotContain("[lang]", validate.Out, StringComparison.Ordinal);

        // and the import writes into it (the app shows this file, so it is the file of this language)
        var incoming = dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Fixture.Kill] = "{name} beenden" } }));
        var import = Fixture.Run("import", tag, incoming, "--dir", dir.Path);
        Assert.DoesNotContain("[lang]", import.Out, StringComparison.Ordinal);
        Assert.Equal(0, import.Exit);
        Assert.Contains("\"_lang\": \"" + tag + "\"", dir.Read(tag), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("")]
    [InlineData("german")]
    public void A_lang_the_app_reads_as_another_language_or_not_at_all_is_an_error(string written)
    {
        using var dir = new TempDir();
        dir.Write("de", Fixture.File("de", (Fixture.Hello, "Hallo")).Replace("\"_lang\": \"de\"", "\"_lang\": \"" + written + "\"", StringComparison.Ordinal));
        var validate = Fixture.Run("validate", "de", "--dir", dir.Path);
        Assert.Equal(1, validate.Exit);
        Assert.Contains("[lang] de", validate.Out, StringComparison.Ordinal);

        var before = File.ReadAllBytes(dir.FileOf("de"));
        var import = Fixture.Run("import", "de", dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Fixture.Kill] = "{name} beenden" } })), "--dir", dir.Path);
        Assert.Equal(1, import.Exit);
        Assert.Contains("[lang]", import.Out, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(dir.FileOf("de")));
    }

    // ---- L2: the values an option takes ------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_translation_may_not_change_the_values_the_help_lists_for_an_option()
    {
        Assert.Empty(Eval(Globals, "Global: --lang ja|en  Anzeigesprache   -h/--help  Hilfe"));

        foreach (var changed in new[] { "Global: --lang de|fr  Anzeigesprache   -h/--help  Hilfe", "Global: --lang ja | en  Anzeigesprache   -h/--help  Hilfe", "Global: --Sprache ja|en  Anzeigesprache   -h/--help  Hilfe" })
        {
            var finding = Assert.Single(Eval(Globals, changed));
            Assert.Equal((Severity.Error, "literal"), (finding.Severity, finding.Code));
            Assert.Contains("--lang ja|en", finding.Message, StringComparison.Ordinal);
        }

        // one more value is a changed list too (caught by the '|' count of the structure rule before the literal is looked at)
        var more = Assert.Single(Eval(Globals, "Global: --lang ja|en|de  Anzeigesprache   -h/--help  Hilfe"));
        Assert.Equal((Severity.Error, "structure"), (more.Severity, more.Code));

        // it is an error at import and at validate, not only a function of the tool
        using var dir = new TempDir();
        var bad = new StringWriter();
        var exit = I18nCli.Run(["import", "de", dir.Incoming(JsonSerializer.Serialize(new { entries = new Dictionary<string, string> { [Globals] = "Global: --lang de|fr  Anzeigesprache   -h/--help  Hilfe" } })), "--dir", dir.Path], bad, new StringWriter(), Own);
        Assert.Equal(1, exit);
        Assert.Contains($"[literal] de {Globals}", bad.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(dir.FileOf("de")));

        dir.Write("de", TranslationFile.Render("de", "0.8.0", [KeyValuePair.Create(Globals, ("Global: --lang de|fr  Anzeigesprache   -h/--help  Hilfe", TranslationOverlay.SourceHash(GlobalsEn)))]));
        var validate = new StringWriter();
        Assert.Equal(1, I18nCli.Run(["validate", "de", "--dir", dir.Path], validate, new StringWriter(), Own));
        Assert.Contains($"[literal] de {Globals}", validate.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Global: --lang ja|en  display", "--lang ja|en")]
    [InlineData("Use --theme system|light|dark or --lang=ja|en.", "--theme system|light|dark,--lang=ja|en")]
    [InlineData("--dry-run and --yes", "")]                          // an option with no list of values is not a literal (option names are covered by the guide)
    [InlineData("Choose a|b", "")]
    [InlineData("JSON (*.json)|*.json|All|*.*", "")]               // a file filter has its own rule
    public void The_protected_pieces_are_an_option_followed_by_its_list_of_values(string english, string expected)
    {
        Assert.Equal(expected.Length == 0 ? [] : expected.Split(','), EntryCheck.ProtectedLiterals(english));
    }

    [Fact]
    public void The_real_command_line_help_is_covered_and_a_changed_value_list_is_refused()
    {
        var real = SourceCatalog.Discover();
        var english = real.EnglishOf("cli.help.globals")!;
        Assert.Contains("--lang ja|en|zh-Hans|zh-Hant|ko|es|pt-BR|de|fr|ru", EntryCheck.ProtectedLiterals(english));

        var changed = english.Replace("--lang ja|en|zh-Hans|zh-Hant|ko|es|pt-BR|de|fr|ru", "--lang en|ja|zh-Hans|zh-Hant|ko|es|pt-BR|de|fr|ru", StringComparison.Ordinal);
        var finding = Assert.Single(EntryCheck.Evaluate(real, Language.De, "cli.help.globals", changed, TranslationOverlay.SourceHash(english), strict: false), f => f.Severity == Severity.Error);
        Assert.Equal("literal", finding.Code);
        Assert.DoesNotContain(EntryCheck.Evaluate(real, Language.De, "cli.help.globals", english.Replace("display language", "Anzeigesprache", StringComparison.Ordinal), TranslationOverlay.SourceHash(english), strict: false),
            f => f.Severity == Severity.Error);
    }

    // ---- A1: the English plural keys must carry {count} by that very name ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("{n} files")]
    [InlineData("{count:N0} files")]
    [InlineData("{ count } files")]
    [InlineData("{Count} files")]
    public void A_plural_form_whose_english_counts_under_another_name_is_a_fault_of_the_table_and_validate_says_so(string other)
    {
        var key = "zz.i18ntool.r2.a1." + (other.GetHashCode() & 0xFFFF).ToString("X4");
        var catalog = new SourceCatalog(
        [
            new StringEntry(key + "#one", "1", "{count} file"),
            new StringEntry(key + "#other", "多", other),
        ]);
        Assert.Contains(catalog.Problems, p => p.Contains(key + "#other", StringComparison.Ordinal) && p.Contains("{count}", StringComparison.Ordinal));

        using var dir = new TempDir();
        dir.Write("de", TranslationFile.Render("de", "0.8.0", []));
        var output = new StringWriter();
        Assert.Equal(1, I18nCli.Run(["validate", "de", "--dir", dir.Path], output, new StringWriter(), catalog));
        Assert.Contains("[source]", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_colon_in_a_placeholder_name_is_a_fault_of_the_table_in_a_plain_key_and_in_a_plural_form()
    {
        var plain = new SourceCatalog([new StringEntry("zz.i18ntool.r2.a1.colon", "{x:N0}", "{x:N0} items")]);
        Assert.Contains(plain.Problems, p => p.Contains("':'", StringComparison.Ordinal));
        var form = new SourceCatalog([new StringEntry("zz.i18ntool.r2.a1.colon2#other", "多", "{count:N0} items")]);
        Assert.Equal(2, form.Problems.Count);      // no {count} by that name, and the colon
    }

    [Fact]
    public void Every_plural_form_of_the_real_english_table_says_count_and_no_placeholder_name_has_a_colon()
    {
        var real = SourceCatalog.Discover();
        foreach (var entry in real.Entries)
        {
            foreach (var name in Strings.Placeholders(entry.En).Concat(Strings.Placeholders(entry.Ja)))
            {
                Assert.DoesNotContain(':', name);
            }

            if (entry.Key.Contains('#', StringComparison.Ordinal))
            {
                Assert.Contains("count", Strings.Placeholders(entry.En));
            }
        }
    }

    // ---- A2: the English a form is hashed against: own form, then #other, then the bare key -------------------------------------------------------------------------------------

    [Fact]
    public void The_export_gives_each_slot_the_english_the_app_hashes_it_against_in_the_order_own_other_bare()
    {
        const string withOther = "zz.i18ntool.r2.a2.other";
        const string bareOnly = "zz.i18ntool.r2.a2.bare";
        var catalog = new SourceCatalog(
        [
            new StringEntry(withOther + "#one", "1 件", "{count} thing"),
            new StringEntry(withOther + "#other", "多件", "{count} things"),
            new StringEntry(bareOnly, "件", "{count} items here"),
            new StringEntry(bareOnly + "#one", "1 件", "{count} item here"),
        ]);
        using var dir = new TempDir();
        var output = new StringWriter();
        Assert.Equal(0, I18nCli.Run(["export", "ru", "--dir", dir.Path], output, new StringWriter(), catalog));
        using var json = Fixture.Parse(output.ToString());

        foreach (var entry in json.RootElement.GetProperty("entries").EnumerateArray())
        {
            var key = entry.GetProperty("key").GetString()!;
            var group = key.Contains('#', StringComparison.Ordinal) ? key[..key.LastIndexOf('#')] : key;
            var english = Strings.EnglishOfForm(group, key)!;
            Assert.Equal(english, entry.GetProperty("en").GetString());
            Assert.Equal(TranslationOverlay.SourceHash(english), entry.GetProperty("src").GetString());
        }

        Assert.Equal("{count} thing", Fixture.EntryOf(json, withOther + "#one").GetProperty("en").GetString());
        Assert.Equal("{count} things", Fixture.EntryOf(json, withOther + "#few").GetProperty("en").GetString());      // no own English: that of #other
        Assert.Equal("{count} items here", Fixture.EntryOf(json, bareOnly + "#few").GetProperty("en").GetString());    // no #other either: the bare key
        Assert.Equal("{count} item here", Fixture.EntryOf(json, bareOnly + "#one").GetProperty("en").GetString());
        Assert.Equal("件", Fixture.EntryOf(json, bareOnly + "#few").GetProperty("ja").GetString());
        Assert.Equal("多件", Fixture.EntryOf(json, withOther + "#many").GetProperty("ja").GetString());
    }

    // ---- A5: core.lang.notavailable is never a slot ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_refusal_text_of_an_unavailable_language_is_not_exported_in_any_language_and_a_translation_of_it_is_an_error()
    {
        var notAvailable = Strings.All.Single(e => e.Key == "core.lang.notavailable");
        var catalog = new SourceCatalog([notAvailable, new StringEntry(Plain, "こんにちは", "Hello")]);
        foreach (var language in PluralPlan.TranslationLanguages)
        {
            Assert.Equal([Plain], catalog.Slots(language).Select(s => s.Key));
            var output = new StringWriter();
            var error = new StringWriter();
            using var dir = new TempDir();
            var exit = I18nCli.Run(["export", LanguageTags.ToTag(language), "--dir", dir.Path], output, error, catalog);
            Assert.True(exit == 0, LanguageTags.ToTag(language) + ": " + error);
            Assert.DoesNotContain("core.lang.notavailable", output.ToString(), StringComparison.Ordinal);
        }

        var finding = Assert.Single(EntryCheck.Evaluate(catalog, Language.De, "core.lang.notavailable", "x", "y", strict: false));
        Assert.Equal((Severity.Error, "excluded"), (finding.Severity, finding.Code));
    }
}

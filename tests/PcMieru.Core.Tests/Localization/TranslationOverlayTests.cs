using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PcMieru.Core.Tests.Localization;

/// <summary>
/// The translation files of the languages that are not in the C# table. Every test injects its own file (a MemoryStream) into its own <see cref="TranslationOverlay"/>, so nothing here
/// depends on a translation being shipped and nothing touches the embedded files except the last group, which pins that they are well-formed stubs.
/// </summary>
public class TranslationOverlayTests
{
    private const string Plain = "core.i18ntest.plain";
    private const string NoHolder = "core.i18ntest.noholder";
    private const string Files = "core.i18ntest.files";
    private const string PlainOnly = "core.i18ntest.plainonly";

    private const string PlainEn = "Hello {n}";
    private const string FilesEn = "{count} files";
    private const string FileOneEn = "{count} file";

    static TranslationOverlayTests()
    {
        Strings.Register(
        [
            new StringEntry(Plain, "こんにちは {n}", PlainEn),
            new StringEntry(NoHolder, "あ", "Plain"),
            new StringEntry(Files, "{count} 個", FilesEn),
            new StringEntry(Files + "#one", "{count} 個", FileOneEn),
            new StringEntry(Files + "#other", "{count} 個", FilesEn),
            new StringEntry(PlainOnly, "{n} 件を実行", "Run {n} items"),
        ]);
    }

    private static string Doc(string lang, params (string Key, string Text, string Src)[] entries)
    {
        var table = entries.ToDictionary(e => e.Key, e => new Dictionary<string, string> { ["t"] = e.Text, ["src"] = e.Src });
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["_lang"] = lang, ["_srcVersion"] = "0.8.0", ["entries"] = table });
    }

    private static string H(string english) => TranslationOverlay.SourceHash(english);

    private static TranslationOverlay Over(Language language, string json) => Over(language, () => new MemoryStream(Encoding.UTF8.GetBytes(json)));

    private static TranslationOverlay Over(Language language, Func<Stream?> open) => new(l => l == language ? open() : null);

    // ---- a good file ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_translation_is_used_in_its_language_and_only_there()
    {
        var overlay = Over(Language.De, Doc("de", (Plain, "Hallo {n}", H(PlainEn))));

        Assert.Equal("Hallo {n}", Strings.Get(Plain, Language.De, overlay));
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.En, overlay));
        Assert.Equal("こんにちは {n}", Strings.Get(Plain, Language.Ja, overlay));
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.Fr, overlay));
        Assert.DoesNotContain(overlay.Diagnostics, d => d.StartsWith("de:", StringComparison.Ordinal));
        Assert.Equal(1, overlay.EntryCount(Language.De));
    }

    [Fact]
    public void A_key_the_file_does_not_have_falls_back_to_english_without_a_complaint()
    {
        var overlay = Over(Language.De, Doc("de", (Plain, "Hallo {n}", H(PlainEn))));

        Assert.Equal("Plain", Strings.Get(NoHolder, Language.De, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void A_key_nobody_registered_is_shown_in_brackets_in_every_language()
    {
        var overlay = Over(Language.De, Doc("de"));
        foreach (var language in LanguageTags.All)
        {
            Assert.Equal("[core.i18ntest.nope]", Strings.Get("core.i18ntest.nope", language, overlay));
        }
    }

    [Fact]
    public void A_file_with_comments_trailing_commas_and_a_byte_order_mark_is_read()
    {
        var json = "﻿// translated by hand\n{ \"_lang\": \"de\", \"entries\": { \"" + Plain + "\": { \"t\": \"Hallo {n}\", \"src\": \"" + H(PlainEn) + "\", }, }, }";
        var overlay = Over(Language.De, () => new MemoryStream(new UTF8Encoding(false).GetBytes(json)));
        Assert.Equal("Hallo {n}", Strings.Get(Plain, Language.De, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void A_file_without_the_optional_header_fields_is_read()
    {
        var json = "{ \"entries\": { \"" + Plain + "\": { \"t\": \"Hallo {n}\", \"src\": \"" + H(PlainEn) + "\" } } }";
        var overlay = Over(Language.De, json);
        Assert.Equal("Hallo {n}", Strings.Get(Plain, Language.De, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    // ---- the translation is older than the English ---------------------------------------------------------------------------------------

    [Fact]
    public void A_translation_made_from_older_english_is_not_used_and_the_reason_is_recorded()
    {
        var overlay = Over(Language.De, Doc("de", (Plain, "Hallo {n}", H("Hello old {n}"))));

        Assert.Equal(PlainEn, Strings.Get(Plain, Language.De, overlay));
        var note = Assert.Single(overlay.Diagnostics);
        Assert.Contains(Plain, note, StringComparison.Ordinal);
        Assert.Contains("older English", note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reworded_english_makes_the_translation_drop_out_at_once_and_a_repeated_ask_adds_no_second_note()
    {
        var overlay = Over(Language.De, Doc("de", (Plain, "Hallo {n}", H(PlainEn))));

        Assert.True(overlay.TryGet(Language.De, Plain, PlainEn, false, out var first));
        Assert.Equal("Hallo {n}", first);
        Assert.False(overlay.TryGet(Language.De, Plain, "Hello again {n}", false, out var second));
        Assert.Equal(string.Empty, second);
        for (var i = 0; i < 20; i++)
        {
            Assert.False(overlay.TryGet(Language.De, Plain, "Hello again {n}", false, out _));
        }

        Assert.Single(overlay.Diagnostics);
        Assert.True(overlay.TryGet(Language.De, Plain, PlainEn, false, out _));
    }

    [Fact]
    public void The_hash_is_the_first_eight_bytes_of_sha256_in_lower_case_hex()
    {
        Assert.Equal("ba7816bf8f01cfea", TranslationOverlay.SourceHash("abc"));
        Assert.Equal(16, TranslationOverlay.SourceHash("日本語").Length);
        Assert.Matches("^[0-9a-f]{16}$", TranslationOverlay.SourceHash("anything {x}"));
        Assert.NotEqual(TranslationOverlay.SourceHash("Hello {n}"), TranslationOverlay.SourceHash("Hello {n} "));
    }

    // ---- placeholders --------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Hallo")]
    [InlineData("Hallo {m}")]
    [InlineData("Hallo {n} {m}")]
    [InlineData("Hallo {N}")]
    public void A_translation_that_loses_or_invents_a_placeholder_is_not_used(string translated)
    {
        var overlay = Over(Language.De, Doc("de", (Plain, translated, H(PlainEn))));

        Assert.Equal(PlainEn, Strings.Get(Plain, Language.De, overlay));
        Assert.Contains("placeholders", Assert.Single(overlay.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void The_order_of_the_placeholders_and_their_repeats_are_free()
    {
        var overlay = Over(Language.De, Doc("de", (Plain, "{n} Hallo {n}", H(PlainEn))));
        Assert.Equal("{n} Hallo {n}", Strings.Get(Plain, Language.De, overlay));
    }

    // ---- files that are broken ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not json")]
    [InlineData("{\"_lang\":\"de\",\"entries\":{\"core.i18ntest.plain\":{\"t\":\"Hallo {n")]
    [InlineData("\0\0\u0001garbage ÿþ")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("{\"entries\": []}")]
    [InlineData("{\"entries\": \"x\"}")]
    [InlineData("{\"_lang\": \"fr\", \"entries\": {}}")]
    public void A_broken_file_never_throws_and_gives_english_with_a_reason(string json)
    {
        var overlay = Over(Language.De, json);

        var text = Strings.Get(Plain, Language.De, overlay);
        Assert.Equal(PlainEn, text);
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.De, overlay));
        Assert.Equal(0, overlay.EntryCount(Language.De));
        Assert.Single(overlay.Diagnostics);
        Assert.StartsWith("de:", overlay.Diagnostics[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_made_for_another_language_is_refused_whole()
    {
        var overlay = Over(Language.De, Doc("fr", (Plain, "Bonjour {n}", H(PlainEn))));

        Assert.Equal(PlainEn, Strings.Get(Plain, Language.De, overlay));
        Assert.Contains("'fr'", Assert.Single(overlay.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_too_large_is_ignored()
    {
        var overlay = Over(Language.De, () => new MemoryStream(new byte[16 * 1024 * 1024 + 1]));

        Assert.Equal(PlainEn, Strings.Get(Plain, Language.De, overlay));
        Assert.Contains("larger", Assert.Single(overlay.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void A_language_with_no_file_gives_english_and_says_so_once()
    {
        var overlay = new TranslationOverlay(_ => null);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(PlainEn, Strings.Get(Plain, Language.Ru, overlay));
        }

        Assert.Equal("ru: no translation file.", Assert.Single(overlay.Diagnostics));
    }

    [Fact]
    public void A_file_that_cannot_be_opened_or_read_gives_english()
    {
        var failing = new TranslationOverlay(_ => throw new IOException("disk gone"));
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.Ko, failing));
        Assert.Contains("ko:", Assert.Single(failing.Diagnostics), StringComparison.Ordinal);

        var denied = new TranslationOverlay(_ => throw new UnauthorizedAccessException());
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.Es, denied));
        Assert.Single(denied.Diagnostics);

        var halfway = new TranslationOverlay(_ => new ThrowingStream());
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.Fr, halfway));
        Assert.Single(halfway.Diagnostics);
    }

    [Fact]
    public void Entries_that_are_damaged_are_skipped_and_the_good_ones_still_work()
    {
        var json = "{ \"_lang\": \"de\", \"entries\": {"
            + "\"" + Plain + "\": { \"t\": \"Hallo {n}\", \"src\": \"" + H(PlainEn) + "\" },"
            + "\"core.i18ntest.a\": { \"t\": \"x\" },"
            + "\"core.i18ntest.b\": { \"src\": \"abc\" },"
            + "\"core.i18ntest.c\": { \"t\": \"\", \"src\": \"abc\" },"
            + "\"core.i18ntest.d\": { \"t\": 5, \"src\": \"abc\" },"
            + "\"core.i18ntest.e\": \"just text\","
            + "\"core.i18ntest.f\": null } }";
        var overlay = Over(Language.De, json);

        Assert.Equal("Hallo {n}", Strings.Get(Plain, Language.De, overlay));
        Assert.Equal(1, overlay.EntryCount(Language.De));
        var note = Assert.Single(overlay.Diagnostics);
        Assert.Contains("6 entries", note, StringComparison.Ordinal);
    }

    // ---- which languages read a file, and how often ----------------------------------------------------------------------------------

    [Fact]
    public void Ja_en_and_the_pseudo_locale_never_ask_for_a_file()
    {
        var asked = new List<Language>();
        var overlay = new TranslationOverlay(l =>
        {
            asked.Add(l);
            return null;
        });

        Assert.Equal("こんにちは {n}", Strings.Get(Plain, Language.Ja, overlay));
        Assert.Equal(PlainEn, Strings.Get(Plain, Language.En, overlay));
        Assert.StartsWith("[", Strings.Get(Plain, Language.Qps, overlay), StringComparison.Ordinal);
        Assert.Empty(asked);
        Assert.Equal(0, overlay.EntryCount(Language.Ja));
        Assert.Equal(0, overlay.EntryCount(Language.En));
        Assert.Equal(0, overlay.EntryCount(Language.Qps));
        Assert.Empty(asked);
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void A_language_is_read_when_first_asked_for_and_once()
    {
        var opened = 0;
        var overlay = new TranslationOverlay(l =>
        {
            Interlocked.Increment(ref opened);
            return new MemoryStream(Encoding.UTF8.GetBytes(Doc(LanguageTags.ToTag(l), (Plain, "x {n}", H(PlainEn)))));
        });

        Assert.Equal(0, opened);
        for (var i = 0; i < 50; i++)
        {
            Strings.Get(Plain, Language.De, overlay);
        }

        Assert.Equal(1, opened);
        Strings.Get(Plain, Language.Fr, overlay);
        Assert.Equal(2, opened);
    }

    [Fact]
    public void Asking_from_many_threads_reads_the_file_once_and_gets_the_same_answer()
    {
        var opened = 0;
        var overlay = Over(Language.De, () =>
        {
            Interlocked.Increment(ref opened);
            return new MemoryStream(Encoding.UTF8.GetBytes(Doc("de", (Plain, "Hallo {n}", H(PlainEn)), (NoHolder, "Schlicht", H("old")))));
        });

        var wrong = 0;
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 4 }, _ =>
        {
            if (Strings.Get(Plain, Language.De, overlay) != "Hallo {n}" || Strings.Get(NoHolder, Language.De, overlay) != "Plain")
            {
                Interlocked.Increment(ref wrong);
            }
        });

        Assert.Equal(0, wrong);
        Assert.Equal(1, opened);
        Assert.Single(overlay.Diagnostics);
    }

    [Fact]
    public void A_number_that_is_no_language_gets_english_and_never_throws()
    {
        var overlay = Over(Language.De, Doc("de", (Plain, "Hallo {n}", H(PlainEn))));

        Assert.Equal(PlainEn, Strings.Get(Plain, (Language)99, overlay));
        Assert.Equal(PlainEn, Strings.Get(Plain, (Language)(-1), overlay));
        Assert.Equal(0, overlay.EntryCount((Language)99));
        Assert.Null(TranslationOverlay.ResourceName((Language)99));
    }

    [Fact]
    public void A_folder_of_files_works_like_the_embedded_ones()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcmieru-i18n-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            System.IO.File.WriteAllText(Path.Combine(dir, "pt-BR.json"), Doc("pt-BR", (Plain, "Olá {n}", H(PlainEn))), new UTF8Encoding(false));
            var overlay = TranslationOverlay.FromDirectory(dir);

            Assert.Equal("Olá {n}", Strings.Get(Plain, Language.PtBr, overlay));
            Assert.Equal(PlainEn, Strings.Get(Plain, Language.Ru, overlay));
            Assert.Contains("ru: no translation file.", overlay.Diagnostics);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- plural forms --------------------------------------------------------------------------------------------------------------------

    private static TranslationOverlay Russian() => Over(Language.Ru, Doc("ru",
        (Files + "#one", "{count} файл", H(FileOneEn)),
        (Files + "#few", "{count} файла", H(FilesEn)),
        (Files + "#many", "{count} файлов", H(FilesEn)),
        (Files + "#other", "{count} файла", H(FilesEn))));

    [Theory]
    [InlineData("1", "{count} файл")]
    [InlineData("21", "{count} файл")]
    [InlineData("2", "{count} файла")]
    [InlineData("24", "{count} файла")]
    [InlineData("5", "{count} файлов")]
    [InlineData("11", "{count} файлов")]
    [InlineData("12", "{count} файлов")]
    [InlineData("25", "{count} файлов")]
    [InlineData("0", "{count} файлов")]
    [InlineData("1.5", "{count} файла")]
    public void Russian_plural_forms_are_picked_by_the_cldr_category(string count, string expected)
    {
        Assert.Equal(expected, Strings.GetPlural(Files, decimal.Parse(count, CultureInfo.InvariantCulture), Language.Ru, Russian()));
    }

    [Fact]
    public void The_count_is_filled_in_and_a_count_the_caller_passes_wins()
    {
        var overlay = Russian();
        Assert.Equal("21 файл", Strings.FormatPlural(Files, 21m, null, Language.Ru, overlay));
        Assert.Equal("22 файла", Strings.FormatPlural(Files, 22m, new Dictionary<string, string> { ["other"] = "x" }, Language.Ru, overlay));
        Assert.Equal("двадцать один файл", Strings.FormatPlural(Files, 21m, new Dictionary<string, string> { ["count"] = "двадцать один" }, Language.Ru, overlay));
        Assert.Equal("1.5 файла", Strings.FormatPlural(Files, 1.5m, null, Language.Ru, overlay));
    }

    [Fact]
    public void A_language_with_no_usable_text_falls_back_to_the_english_forms_under_the_english_rule()
    {
        var overlay = new TranslationOverlay(_ => null);

        Assert.Equal(FileOneEn, Strings.GetPlural(Files, 1m, Language.Ru, overlay));
        Assert.Equal(FilesEn, Strings.GetPlural(Files, 2m, Language.Ru, overlay));
        Assert.Equal(FilesEn, Strings.GetPlural(Files, 5m, Language.Ru, overlay));
        Assert.Equal(FileOneEn, Strings.GetPlural(Files, 1m, Language.De, overlay));
        Assert.Equal("1 file", Strings.FormatPlural(Files, 1m, null, Language.Ko, overlay));
        Assert.Equal("5 files", Strings.FormatPlural(Files, 5m, null, Language.Fr, overlay));
    }

    [Fact]
    public void Ja_and_en_pick_their_own_columns_and_the_pseudo_locale_the_english_rule()
    {
        var overlay = new TranslationOverlay(_ => null);

        Assert.Equal("1 個", Strings.FormatPlural(Files, 1m, null, Language.Ja, overlay));
        Assert.Equal("2 個", Strings.FormatPlural(Files, 2m, null, Language.Ja, overlay));
        Assert.Equal("1 file", Strings.FormatPlural(Files, 1m, null, Language.En, overlay));
        Assert.Equal("2 files", Strings.FormatPlural(Files, 2m, null, Language.En, overlay));
        Assert.Equal(PseudoLocale.Convert(FileOneEn), Strings.GetPlural(Files, 1m, Language.Qps, overlay));
        Assert.Equal(PseudoLocale.Convert(FilesEn), Strings.GetPlural(Files, 2m, Language.Qps, overlay));
        Assert.Contains("{count}", Strings.GetPlural(Files, 2m, Language.Qps, overlay), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_with_no_variants_answers_with_its_one_text_in_every_language()
    {
        var overlay = Over(Language.De, Doc("de", (NoHolder, "Schlicht", H("Plain"))));

        foreach (var count in new[] { 0m, 1m, 2m, 5m, 1.5m })
        {
            Assert.Equal("あ", Strings.GetPlural(NoHolder, count, Language.Ja, overlay));
            Assert.Equal("Plain", Strings.GetPlural(NoHolder, count, Language.En, overlay));
            Assert.Equal("Schlicht", Strings.GetPlural(NoHolder, count, Language.De, overlay));
            Assert.Equal("Plain", Strings.GetPlural(NoHolder, count, Language.Fr, overlay));
        }

        Assert.Equal("[core.i18ntest.nope]", Strings.GetPlural("core.i18ntest.nope", 2m, Language.Ru, overlay));
        Assert.Equal("[core.i18ntest.nope]", Strings.GetPlural("core.i18ntest.nope", 2m, Language.En, overlay));
        Assert.Equal("[core.i18ntest.nope]", Strings.GetPlural("core.i18ntest.nope", 2m, Language.Qps, overlay));
    }

    [Fact]
    public void A_variant_may_leave_out_the_count_but_never_add_a_placeholder()
    {
        var left = Over(Language.Ru, Doc("ru", (Files + "#one", "один файл", H(FileOneEn))));
        Assert.Equal("один файл", Strings.GetPlural(Files, 1m, Language.Ru, left));
        Assert.Empty(left.Diagnostics);

        var added = Over(Language.Ru, Doc("ru", (Files + "#one", "{count} файл {extra}", H(FileOneEn))));
        Assert.Equal(FileOneEn, Strings.GetPlural(Files, 1m, Language.Ru, added));
        Assert.Contains("placeholders", Assert.Single(added.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_key_may_not_leave_its_placeholder_out_even_when_it_is_asked_through_the_plural_api()
    {
        var overlay = Over(Language.Ru, Doc("ru", (Files, "файлы", H(FilesEn))));

        Assert.Equal(FilesEn, Strings.GetPlural(Files, 5m, Language.Ru, overlay));
        Assert.Single(overlay.Diagnostics);
    }

    [Fact]
    public void A_variant_is_checked_against_the_english_of_that_variant_when_it_has_one()
    {
        // "#one" has its own English ("{count} file"), so a translation of it that was hashed from the plain key's English ("{count} files") is out of date.
        var overlay = Over(Language.Ru, Doc("ru", (Files + "#one", "{count} файл", H(FilesEn))));

        Assert.Equal(FileOneEn, Strings.GetPlural(Files, 1m, Language.Ru, overlay));
        Assert.Contains("older English", Assert.Single(overlay.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void A_variant_of_a_key_that_has_no_such_variant_in_english_is_checked_against_the_plain_key()
    {
        var overlay = Over(Language.Ru, Doc("ru", (PlainOnly + "#few", "Запуск {n}", H("Run {n} items"))));

        Assert.Equal("Запуск {n}", Strings.GetPlural(PlainOnly, 2m, Language.Ru, overlay));
        Assert.Equal("Run {n} items", Strings.GetPlural(PlainOnly, 5m, Language.Ru, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void When_the_category_has_no_translation_the_next_form_is_tried_before_english()
    {
        // only "#other" is translated: a Russian "one" count falls to "#other" (the chain is #one, #other, plain key).
        var overlay = Over(Language.Ru, Doc("ru", (Files + "#other", "{count} файла", H(FilesEn))));

        Assert.Equal("{count} файла", Strings.GetPlural(Files, 1m, Language.Ru, overlay));
        Assert.Equal("{count} файла", Strings.GetPlural(Files, 5m, Language.Ru, overlay));
    }

    // ---- the files that are shipped --------------------------------------------------------------------------------------------------

    private static readonly Language[] Shipped =
    [
        Language.ZhHans, Language.ZhHant, Language.Ko, Language.Es, Language.PtBr, Language.De, Language.Fr, Language.Ru,
    ];

    public static TheoryData<Language> ShippedLanguages
    {
        get
        {
            var data = new TheoryData<Language>();
            foreach (var language in Shipped)
            {
                data.Add(language);
            }

            return data;
        }
    }

    [Fact]
    public void Exactly_the_eight_stub_files_are_embedded()
    {
        var names = typeof(TranslationOverlay).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("PcMieru.Core.i18n.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var expected = Shipped.Select(l => TranslationOverlay.ResourceName(l)!).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(8, expected.Length);
        Assert.Equal(expected, names);
    }

    [Theory]
    [MemberData(nameof(ShippedLanguages))]
    public void A_shipped_file_is_valid_json_for_its_own_language_and_has_no_entries_yet(Language language)
    {
        using var stream = typeof(TranslationOverlay).Assembly.GetManifestResourceStream(TranslationOverlay.ResourceName(language)!);
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        Assert.Equal(LanguageTags.ToTag(language), root.GetProperty("_lang").GetString());
        Assert.Equal(JsonValueKind.Object, root.GetProperty("entries").ValueKind);
        Assert.Empty(root.GetProperty("entries").EnumerateObject());
    }

    [Fact]
    public void The_default_overlay_reads_every_shipped_file_without_a_complaint_and_falls_back_to_english()
    {
        foreach (var language in Shipped)
        {
            Assert.Equal(0, TranslationOverlay.Default.EntryCount(language));
            Assert.Equal("Plain", Strings.Get(NoHolder, language));
            Assert.Equal(FileOneEn, Strings.GetPlural(Files, 1m, language));
        }

        Assert.Empty(Strings.TranslationDiagnostics);
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("read failed");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

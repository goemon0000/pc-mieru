using System.Text;
using System.Text.Json;

namespace PcMieru.Core.Tests.Localization;

/// <summary>
/// The plural-form rules of <see cref="TranslationOverlay"/> that depend on the whole group (a form is judged together with the group's "other" English), and the cache that must not mix up
/// the answer for a plain key with the answer for a form.
/// </summary>
public class TranslationOverlayFormsTests
{
    // A group whose English "one" form says "One file" (no count) while its "other" form has {count}.
    private const string Group = "core.i18ntest.formsgroup";

    // A key that is a form key written out in full: asked through Get it is a plain key, asked through GetPlural("...cache", n) its "#one" is a form.
    private const string Cache = "core.i18ntest.cache";
    private const string CacheEnglish = "{count} files in {folder}";

    // A group whose "other" form alone has {folder}: only a plural ask may borrow the group's placeholders, a plain ask of the key "...#one" never does.
    private const string Borrow = "core.i18ntest.borrowgroup";

    static TranslationOverlayFormsTests()
    {
        Strings.Register(
        [
            new StringEntry(Borrow + "#one", "{count} 個", "{count} file"),
            new StringEntry(Borrow + "#other", "{folder} に {count} 個", "{count} files in {folder}"),
            new StringEntry(Group + "#one", "ファイル 1 個", "One file"),
            new StringEntry(Group + "#other", "{count} 個のファイル", "{count} files"),
            new StringEntry(Cache + "#one", "{folder} に {count} 個", CacheEnglish),
            new StringEntry(Cache + "#other", "{folder} に {count} 個", CacheEnglish),
        ]);
    }

    private static string Doc(string lang, params (string Key, string Text, string Src)[] entries)
    {
        var table = entries.ToDictionary(e => e.Key, e => new Dictionary<string, string> { ["t"] = e.Text, ["src"] = e.Src });
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["_lang"] = lang, ["_srcVersion"] = "0.8.0", ["entries"] = table });
    }

    private static TranslationOverlay Over(Language language, string json) =>
        new(l => l == language ? new MemoryStream(Encoding.UTF8.GetBytes(json)) : null);

    private static string H(string english) => TranslationOverlay.SourceHash(english);

    [Fact]
    public void A_form_may_carry_the_count_the_english_of_its_own_form_leaves_out_when_the_group_has_it()
    {
        // Russian "one" is also used for 21 and 101, so it has to say the number: "{count} файл". The English "One file" has no {count}, the group's "other" form has.
        Assert.Equal(TranslationProblem.None, TranslationOverlay.Check(Language.Ru, Group + "#one", "One file", "{count} файл", H("One file"), isVariant: true));

        var overlay = Over(Language.Ru, Doc("ru", (Group + "#one", "{count} файл", H("One file"))));
        Assert.Equal("{count} файл", Strings.GetPlural(Group, 21m, Language.Ru, overlay));
        Assert.Empty(overlay.Diagnostics);
    }

    [Fact]
    public void A_form_for_more_than_one_number_that_leaves_the_count_out_is_refused_when_the_group_has_a_count()
    {
        // "Один файл" would be shown for 21 and 101 as well: wrong, so it is refused although the English of this form itself has no {count}.
        Assert.Equal(TranslationProblem.CountLeftOut, TranslationOverlay.Check(Language.Ru, Group + "#one", "One file", "Один файл", H("One file"), isVariant: true));
        Assert.Equal(TranslationProblem.CountLeftOut, TranslationOverlay.Check(Language.Fr, Group + "#one", "One file", "Un fichier", H("One file"), isVariant: true));

        var overlay = Over(Language.Ru, Doc("ru", (Group + "#one", "Один файл", H("One file"))));
        Assert.Equal("One file", Strings.GetPlural(Group, 1m, Language.Ru, overlay));
        Assert.Contains("leaves out {count}", Assert.Single(overlay.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_form_that_means_exactly_one_may_still_leave_the_count_out()
    {
        Assert.Equal(TranslationProblem.None, TranslationOverlay.Check(Language.De, Group + "#one", "One file", "Eine Datei", H("One file"), isVariant: true));
        Assert.Equal(TranslationProblem.None, TranslationOverlay.Check(Language.Es, Group + "#one", "One file", "Un archivo", H("One file"), isVariant: true));
        Assert.Equal(TranslationProblem.CountLeftOut, TranslationOverlay.Check(Language.De, Group + "#other", "{count} files", "Dateien", H("{count} files"), isVariant: true));
    }

    [Fact]
    public void A_form_still_cannot_bring_in_a_placeholder_neither_form_of_the_group_has()
    {
        Assert.Equal(TranslationProblem.PlaceholdersDiffer, TranslationOverlay.Check(Language.Ru, Group + "#one", "One file", "{count} файл {extra}", H("One file"), isVariant: true));
    }

    [Fact]
    public void A_plain_key_is_not_judged_by_the_group_rule()
    {
        // The plain key has exactly the placeholders of its own English, however a group of the same name looks.
        Assert.Equal(TranslationProblem.PlaceholdersDiffer, TranslationOverlay.Check(Language.Ru, Group, "One file", "{count} файл", H("One file"), isVariant: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_plain_ask_and_a_plural_ask_for_the_same_key_do_not_change_each_others_answer_whatever_comes_first(bool pluralFirst)
    {
        // English "{count} files in {folder}", translation "{count} Dateien": it leaves out {folder}. As a plain key (Get of the key "...#one") that is refused; as a plural form (GetPlural of "...cache" for 1) a form
        // may leave a placeholder out, so it is shown. The two asks share the cache of one overlay, and the order they come in must not matter.
        var overlay = Over(Language.De, Doc("de", (Cache + "#one", "{count} Dateien", H(CacheEnglish))));

        string plain;
        string plural;
        if (pluralFirst)
        {
            plural = Strings.GetPlural(Cache, 1m, Language.De, overlay);
            plain = Strings.Get(Cache + "#one", Language.De, overlay);
        }
        else
        {
            plain = Strings.Get(Cache + "#one", Language.De, overlay);
            plural = Strings.GetPlural(Cache, 1m, Language.De, overlay);
        }

        Assert.Equal("{count} Dateien", plural);
        Assert.Equal(CacheEnglish, plain);
        // and again, now from the cache
        Assert.Equal("{count} Dateien", Strings.GetPlural(Cache, 1m, Language.De, overlay));
        Assert.Equal(CacheEnglish, Strings.Get(Cache + "#one", Language.De, overlay));
    }

    [Fact]
    public void The_placeholders_of_the_other_form_are_borrowed_by_a_plural_ask_only_never_by_a_plain_ask()
    {
        // "{count} Datei" is exactly the English of "#one". As a form it is fine (and "{count} Datei in {folder}" too: the group's {folder} may be used); as a plain key it has to match its own English, and
        // "{count} Datei in {folder}" adds a placeholder the plain English does not have. Without the isVariant condition the plain ask would be judged against {count}+{folder} and the first would be refused.
        var own = "{count} file";
        Assert.Equal(TranslationProblem.None, TranslationOverlay.Check(Language.De, Borrow + "#one", own, "{count} Datei", H(own), isVariant: false));
        Assert.Equal(TranslationProblem.PlaceholdersDiffer, TranslationOverlay.Check(Language.De, Borrow + "#one", own, "{count} Datei in {folder}", H(own), isVariant: false));
        Assert.Equal(TranslationProblem.None, TranslationOverlay.Check(Language.De, Borrow + "#one", own, "{count} Datei", H(own), isVariant: true));
        Assert.Equal(TranslationProblem.None, TranslationOverlay.Check(Language.De, Borrow + "#one", own, "{count} Datei in {folder}", H(own), isVariant: true));

        var overlay = Over(Language.De, Doc("de", (Borrow + "#one", "{count} Datei", H(own))));
        Assert.Equal("{count} Datei", Strings.Get(Borrow + "#one", Language.De, overlay));
        Assert.Equal("{count} Datei", Strings.GetPlural(Borrow, 1m, Language.De, overlay));
        Assert.Empty(overlay.Diagnostics);
    }
}

using PcMieru.Core;
using Xunit;

namespace PcMieru.TestSupport;

// Linked into the Core, Cli and Gui test projects (tests/Shared): one place that says what "every key in every language" has to satisfy.

/// <summary>
/// The sweep behind "<c>Strings.Get</c> never throws and never shows <c>[key]</c> for a key that exists": every registered text, asked in all eleven languages.
/// </summary>
public static class LanguageSweep
{
    /// <summary>
    /// For every entry and every language: the call does not throw, the text is not empty and is not <c>[key]</c>, Ja and En are their own columns, the languages that have no translation file
    /// (all of them, while 0.8.0 ships only empty stubs) answer with the English, and the pseudo-locale keeps the placeholders and is 30 to 50 % longer.
    /// </summary>
    public static int AllKeysAllLanguages(IEnumerable<StringEntry> entries)
    {
        var count = 0;
        foreach (var entry in entries)
        {
            count++;
            var wanted = Strings.Placeholders(entry.En);
            foreach (var language in LanguageTags.All)
            {
                var where = entry.Key + " / " + LanguageTags.ToTag(language);
                var text = Strings.Get(entry.Key, language);
                Assert.False(string.IsNullOrEmpty(text), where + " is empty");
                Assert.NotEqual("[" + entry.Key + "]", text);
                Assert.Equal(wanted, Strings.Placeholders(Strings.Get(entry.Key, Language.En)));
                Assert.Equal(Strings.Placeholders(entry.Ja), Strings.Placeholders(Strings.Get(entry.Key, Language.Ja)));

                switch (language)
                {
                    case Language.Ja:
                        Assert.Equal(entry.Ja, text);
                        break;
                    case Language.En:
                        Assert.Equal(entry.En, text);
                        break;
                    case Language.Qps:
                        Assert.Equal(wanted, Strings.Placeholders(text));
                        Assert.StartsWith("[", text, StringComparison.Ordinal);
                        Assert.EndsWith("]", text, StringComparison.Ordinal);
                        Assert.True(text.Length >= entry.En.Length + 2, where + " is shorter than the English plus its brackets");
                        if (entry.En.Length >= 4)
                        {
                            Assert.InRange((double)text.Length / entry.En.Length, 1.3, 1.5);
                        }

                        break;
                    default:
                        Assert.Equal(wanted, Strings.Placeholders(text));
                        if (TranslationOverlay.Default.EntryCount(language) == 0)
                        {
                            Assert.Equal(entry.En, text);
                        }

                        break;
                }

                // Format and the plural API are the other doors a screen uses; neither may throw for any language either.
                Assert.False(string.IsNullOrEmpty(Strings.Format(entry.Key, null, language)));
                Assert.False(string.IsNullOrEmpty(Strings.GetPlural(entry.Key, 2m, language)));
                Assert.False(string.IsNullOrEmpty(Strings.FormatPlural(entry.Key, 1m, null, language)));
            }
        }

        Assert.True(count > 0, "no keys were given");
        return count;
    }

    /// <summary>
    /// With <c>Strings.Current = Qps</c> the no-language overload answers the pseudo-locale for every key. Changes the global language and puts it back, so call it only from a project whose
    /// tests do not run in parallel.
    /// </summary>
    public static void CurrentPseudoLocaleAnswersEveryKey(IEnumerable<StringEntry> entries)
    {
        var before = Strings.Current;
        try
        {
            Strings.Current = Language.Qps;
            foreach (var entry in entries)
            {
                var text = Strings.Get(entry.Key);
                Assert.Equal(PseudoLocale.Convert(entry.En), text);
                Assert.Equal(Strings.Placeholders(entry.En), Strings.Placeholders(text));
            }
        }
        finally
        {
            Strings.Current = before;
        }

    }
}

namespace PcMieru.Core.Tests.Localization;

public class PseudoLocaleTests
{
    public static TheoryData<string> Samples =>
    [
        "Kill process",
        "Killed {count} of {name}",
        "{0:N2} MB used",
        "{0} / {1}",
        "First line\\nSecond line",
        "<b>Bold</b> and <pid> and {x}",
        "a < b and c > d",
        "Unclosed { brace",
        "Closed only } brace",
        "{}",
        "{a}{b}{c}",
        "100% (3 of 4)",
        "日本語だけ",
        "Mixed 日本語 and English {n}",
        "Line one\nLine two\r\nLine three",
        "x",
        "",
    ];

    [Theory]
    [MemberData(nameof(Samples))]
    public void The_placeholders_are_exactly_the_ones_of_the_english(string english)
    {
        var pseudo = PseudoLocale.Convert(english);
        Assert.Equal(Strings.Placeholders(english), Strings.Placeholders(pseudo));
    }

    [Fact]
    public void Format_specs_escapes_and_tags_come_through_untouched()
    {
        Assert.Contains("{0:N2}", PseudoLocale.Convert("{0:N2} MB used"), StringComparison.Ordinal);
        Assert.Contains("\\n", PseudoLocale.Convert("First line\\nSecond line"), StringComparison.Ordinal);
        var tagged = PseudoLocale.Convert("<b>Bold</b> and <pid> and {name}");
        Assert.Contains("<b>", tagged, StringComparison.Ordinal);
        Assert.Contains("</b>", tagged, StringComparison.Ordinal);
        Assert.Contains("<pid>", tagged, StringComparison.Ordinal);
        Assert.Contains("{name}", tagged, StringComparison.Ordinal);
        Assert.Contains("100%", PseudoLocale.Convert("100% (3 of 4)"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_real_line_break_stays_a_line_break_and_a_comparison_sign_is_not_taken_for_a_tag()
    {
        Assert.Contains("\n", PseudoLocale.Convert("Line one\nLine two"), StringComparison.Ordinal);
        var comparison = PseudoLocale.Convert("a < b and c > d");
        Assert.Contains("<", comparison, StringComparison.Ordinal);
        Assert.Contains("àñđ", comparison, StringComparison.Ordinal);
    }

    [Fact]
    public void Letters_are_accented_and_the_text_is_bracketed()
    {
        var pseudo = PseudoLocale.Convert("Kill process");
        Assert.StartsWith("[", pseudo, StringComparison.Ordinal);
        Assert.EndsWith("]", pseudo, StringComparison.Ordinal);
        Assert.NotEqual("[Kill process]", pseudo);
        Assert.Contains(pseudo.ToCharArray(), ch => ch > 127);
        Assert.Equal("[]", PseudoLocale.Convert(""));
    }

    [Fact]
    public void Text_that_has_no_latin_letters_is_only_bracketed_and_padded()
    {
        var pseudo = PseudoLocale.Convert("日本語だけ");
        Assert.StartsWith("[日本語だけ", pseudo, StringComparison.Ordinal);
        Assert.EndsWith("]", pseudo, StringComparison.Ordinal);
    }

    [Fact]
    public void The_result_is_about_forty_percent_longer_and_never_shorter_than_the_brackets_need()
    {
        foreach (var length in Enumerable.Range(0, 400))
        {
            var english = new string('a', length);
            var pseudo = PseudoLocale.Convert(english);
            Assert.True(pseudo.Length >= length + 2, $"length {length}");
            if (length >= 4)
            {
                var ratio = (double)pseudo.Length / length;
                Assert.InRange(ratio, 1.3, 1.5);
            }
        }
    }

    [Fact]
    public void Converting_never_throws_for_strange_text_and_keeps_the_placeholders()
    {
        var random = new Random(20261215);
        const string alphabet = "ab Z{}<>/\\0:N,!\nあ😀_-";
        for (var round = 0; round < 5000; round++)
        {
            var length = random.Next(0, 40);
            var chars = new char[length];
            for (var k = 0; k < length; k++)
            {
                chars[k] = alphabet[random.Next(alphabet.Length)];
            }

            var english = new string(chars);
            var pseudo = PseudoLocale.Convert(english);
            Assert.True(pseudo.Length >= english.Length + 2, english);
            Assert.True(Strings.Placeholders(english).SequenceEqual(Strings.Placeholders(pseudo)), string.Join(' ', english.Select(ch => ((int)ch).ToString("x", System.Globalization.CultureInfo.InvariantCulture))));
        }
    }

    [Fact]
    public void The_same_text_always_gives_the_same_result()
    {
        Assert.Equal(PseudoLocale.Convert("Kill {name}"), PseudoLocale.Convert("Kill {name}"));
    }
}

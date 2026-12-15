using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace PcMieru.Gui.Tests;

/// <summary>
/// Tofu (the empty box a font draws for a character it has no glyph for). Two things are checked, both with the fonts of this machine and no fallback in between (a glyph is looked up in one named
/// font; GetGlyphIndices marks a missing glyph, so there is nothing to eyeball):
///
/// 1. every character of every Qps text (the accented Latin the pseudo-locale makes, and the brackets and the tilde padding) has a glyph in the font the windows use, so the pseudo-locale
///    run really shows text and not boxes;
/// 2. one line each of representative future languages (Simplified and Traditional Chinese, Korean, Russian, German) has a glyph in the font <see cref="FutureLanguageFonts"/> names for it.
///
/// The src has no function that picks a font per language yet (windows use <c>SystemFonts.MessageBoxFont</c>, and the code boxes use Consolas), so <see cref="FutureLanguageFonts"/> is the scaffold:
/// the table of fonts a future per-language font function must supply. When that function exists, replace the lookup in <see cref="FutureLanguageFonts"/> with a call to it and the test then
/// checks what the screen really gets. The negative controls prove the check can see tofu at all (a Latin UI font has no CJK and no Hangul).
/// </summary>
public sealed class GlyphCoverageTests(ITestOutputHelper output)
{
    /// <summary>The line of each future language: the language, a line that has its own letters (and in German the characters that are not in the English alphabet), the fonts that may draw it.</summary>
    internal static readonly (string Language, string Line, string[] Fonts)[] FutureLanguageFonts =
    [
        ("zh-Hans", "简体中文：显示设置、处理器和内存", ["Microsoft YaHei UI"]),
        ("zh-Hant", "繁體中文：顯示設定、處理器與記憶體", ["Microsoft JhengHei UI"]),
        ("ko", "한국어: 화면 설정, 프로세서와 메모리", ["Malgun Gothic"]),
        ("ru", "Русский: параметры экрана, процессор и память", ["Segoe UI"]),
        ("de", "Deutsch: Größe, Äpfel, Übung, Straße, ß ä ö ü", ["Segoe UI"]),
    ];

    private static readonly HashSet<string> BothLanguagesOnPurpose = new(StringComparer.Ordinal) { "core.lang.notavailable" };

    [Fact]
    public void Qps_characters_all_have_a_glyph_in_the_window_font()
    {
        var (characters, whereFound, count) = QpsCharacters();
        var windowFont = SystemFonts.MessageBoxFont?.FontFamily.Name ?? "Segoe UI";
        output.WriteLine($"{characters.Count} different characters in {count} texts; the window font on this machine is {windowFont}");
        // The font the windows use here, and the one they use on a machine that is set to a Latin language: the pseudo-locale is made to run on both.
        foreach (var font in new[] { windowFont, "Segoe UI" }.Distinct(StringComparer.Ordinal))
        {
            var missing = Missing(font, new string([.. characters]));
            Assert.True(missing.Length == 0, $"{font} has no glyph for: " + Describe(missing) + " first seen in " + string.Join(", ", missing.Select(c => whereFound[c]).Distinct()));
        }
    }

    [Fact]
    public void Qps_characters_and_the_ASCII_of_a_code_box_have_a_glyph_in_Consolas()
    {
        // The code boxes (the diagnosis text, the report preview) are drawn in Consolas, not in the window font: one line of every Qps character plus every printable ASCII character.
        var (characters, whereFound, _) = QpsCharacters();
        var line = new string([.. characters, .. Enumerable.Range(0x20, 0x5F).Select(static i => (char)i)]);
        var missing = Missing("Consolas", line);
        Assert.True(missing.Length == 0, "Consolas has no glyph for: " + Describe(missing) + " first seen in " + string.Join(", ", missing.Select(c => whereFound.GetValueOrDefault(c, "ASCII")).Distinct()));
        // Drawn, too: the line comes out as ink (a Consolas that is not installed would be replaced by another font that is).
        Assert.True(Ink("Consolas", line) > line.Length * 4, "Consolas draws hardly any ink");
    }

    /// <summary>Every character of every Qps text (not the one entry that has Japanese in its English text on purpose), where each was first seen, and how many texts there were.</summary>
    private static (SortedSet<char> Characters, Dictionary<char, string> WhereFound, int Count) QpsCharacters()
    {
        using var locale = Harness.Locale(Language.Qps);
        var characters = new SortedSet<char>();
        var whereFound = new Dictionary<char, string>();
        var count = 0;
        foreach (var entry in Strings.All.Concat(GuiStrings.All))
        {
            count++;
            // Its En text carries the Japanese sentence on purpose (a command-line message that is read before a language is chosen); it is never put in a window.
            if (BothLanguagesOnPurpose.Contains(entry.Key))
            {
                continue;
            }

            foreach (var c in Strings.Get(entry.Key, Language.Qps))
            {
                if (!char.IsControl(c) && characters.Add(c))
                {
                    whereFound[c] = entry.Key;
                }
            }
        }

        // Looked at the texts of the app (a table that is empty has nothing to be missing), and the accents are really there.
        Assert.True(count > 500, "only " + count + " texts");
        Assert.True(characters.Count(static c => c > 0x7F) >= 20, "the pseudo-locale made hardly any accented letter: " + characters.Count);
        return (characters, whereFound, count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void A_line_of_each_future_language_has_a_glyph_in_a_font_that_is_named_for_it(int index)
    {
        var (language, line, fonts) = FutureLanguageFonts[index];
        var best = fonts.Select(font => (Font: font, Missing: Missing(font, line))).OrderBy(static r => r.Missing.Length).First();
        output.WriteLine($"{language}: {best.Font} lacks {best.Missing.Length} of {line.Length} characters");
        Assert.True(best.Missing.Length == 0, $"{language}: no font of {string.Join(", ", fonts)} has a glyph for: " + Describe(best.Missing));
        // Drawn, too: the line comes out as ink (a font that was not there would be replaced by another that is, and a line that is all blank would be a font with empty glyphs).
        Assert.True(Ink(best.Font, line) > line.Length * 4, $"{language}: {best.Font} draws hardly any ink");
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ko")]
    public void A_Latin_only_window_font_cannot_draw_Chinese_or_Korean_so_the_check_sees_tofu(string language)
    {
        // The negative control: Segoe UI has no CJK and no Hangul. If this finds nothing missing, the check above looks at nothing.
        var line = FutureLanguageFonts.First(l => l.Language == language).Line;
        var missing = Missing("Segoe UI", line);
        Assert.True(missing.Length >= line.Length / 2, $"Segoe UI is said to have a glyph for most of the {language} line: only {missing.Length} of {line.Length} missing");
    }

    [Fact]
    public void A_character_no_font_has_is_found_missing()
    {
        // U+0378 is not assigned; no font maps it. The second control, for the Latin side.
        Assert.Equal(["͸"], Missing("Segoe UI", "abc͸").Select(static c => c.ToString()).ToArray());
    }

    /// <summary>The characters of <paramref name="text"/> that the named font has no glyph for (control characters and spaces are not looked up).</summary>
    internal static char[] Missing(string family, string text)
    {
        using var font = new Font(family, 12f);
        Assert.Equal(family, font.FontFamily.Name);
        var wanted = text.Where(static c => !char.IsControl(c)).ToArray();
        var indices = new ushort[wanted.Length];
        var screen = CreateCompatibleDC(IntPtr.Zero);
        var handle = font.ToHfont();
        var old = SelectObject(screen, handle);
        try
        {
            var result = GetGlyphIndicesW(screen, new string(wanted), wanted.Length, indices, GgiMarkNonexistingGlyphs);
            Assert.Equal(wanted.Length, result);
        }
        finally
        {
            SelectObject(screen, old);
            DeleteObject(handle);
            DeleteDC(screen);
        }

        return [.. wanted.Where((_, i) => indices[i] == 0xFFFF).Distinct()];
    }

    private static string Describe(char[] characters) =>
        string.Join(" ", characters.Select(static c => $"U+{(int)c:X4}")) + " (" + new string(characters.Take(40).ToArray()) + ")";

    /// <summary>How many pixels of a line of text came out dark on white, drawn by the font alone (a font of its own is asked for, so nothing but the named font draws).</summary>
    private static int Ink(string family, string text)
    {
        using var font = new Font(family, 12f);
        using var picture = new Bitmap(1200, 60, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(picture))
        {
            g.Clear(Color.White);
            TextRenderer.DrawText(g, text, font, new Rectangle(4, 4, 1190, 52), Color.Black, TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        var ink = 0;
        for (var y = 0; y < picture.Height; y++)
        {
            for (var x = 0; x < picture.Width; x++)
            {
                if (picture.GetPixel(x, y).R < 128)
                {
                    ink++;
                }
            }
        }

        return ink;
    }

    private const uint GgiMarkNonexistingGlyphs = 0x0001;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetGlyphIndicesW(IntPtr dc, string text, int count, [Out] ushort[] indices, uint flags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr dc);
}

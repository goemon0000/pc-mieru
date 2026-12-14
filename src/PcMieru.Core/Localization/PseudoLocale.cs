using System.Text;

namespace PcMieru.Core;

/// <summary>
/// The pseudo-locale (<see cref="Language.Qps"/>, tag qps-ploc): an English text turned into a look-alike that is longer and visibly "not English", so a screen shows at a glance
/// which strings are really translatable (they come out accented), which are hard-coded (they stay plain) and which are cut off (the closing bracket is missing).
/// What is changed: letters get accents (a becomes the same letter with a grave, and so on), and the text is padded to about 140 % of its length and wrapped in [ ].
/// What is never touched, so the result still works as a format: <c>{name}</c> and <c>{0}</c> (any <c>{...}</c>, up to the first <c>}</c> exactly like <see cref="Strings.Placeholders"/>),
/// backslash escapes (<c>\n</c>; a backslash right before a brace is no escape, that brace still opens a placeholder), tags such as <c>&lt;b&gt;</c> and <c>&lt;pid&gt;</c>, digits, punctuation, spaces and line breaks.
/// </summary>
public static class PseudoLocale
{
    /// <summary>How much longer the result is than the English (the brackets count).</summary>
    public const double Growth = 1.4;

    private const string From = "AEIOUCNYSTRLaeioucnyrstldz";
    private const string To = "ÀÉÏÖÜÇÑÝŠŤŔĹàéïöüçñýŕšťĺđž";

    /// <summary>The filler cycle: accented Latin that every UI font has, and that reads as "padding".</summary>
    private const string Filler = "lôrém ïpsüm dôlôr sït âmét ";

    public static string Convert(string english)
    {
        var sb = new StringBuilder(english.Length * 3 / 2 + 8);
        sb.Append('[');
        var i = 0;
        while (i < english.Length)
        {
            var c = english[i];
            if (c == '{')
            {
                var close = english.IndexOf('}', i + 1);
                if (close >= 0)
                {
                    sb.Append(english, i, close - i + 1);
                    i = close + 1;
                    continue;
                }
            }
            else if (c == '<' && i + 1 < english.Length && (char.IsAsciiLetter(english[i + 1]) || english[i + 1] is '/' or '!'))
            {
                var close = english.IndexOf('>', i + 1);
                var nextOpen = english.IndexOf('<', i + 1);
                if (close >= 0 && (nextOpen < 0 || nextOpen > close))
                {
                    // A placeholder that starts inside the tag (<a href="{url}">) is handled as a placeholder, which may well end after the tag: copy the tag only up to it.
                    var brace = english.IndexOf('{', i + 1, close - i - 1);
                    var end = brace >= 0 ? brace : close + 1;
                    sb.Append(english, i, end - i);
                    i = end;
                    continue;
                }
            }
            else if (c == '\\' && i + 1 < english.Length && english[i + 1] != '{')
            {
                sb.Append(c).Append(english[i + 1]);
                i += 2;
                continue;
            }

            var at = From.IndexOf(c);
            sb.Append(at >= 0 ? To[at] : c);
            i++;
        }

        // The brackets add two characters; pad so the whole is about Growth times the English (never shorter than english + 2).
        var target = Math.Max(english.Length + 2, (int)Math.Round(english.Length * Growth, MidpointRounding.AwayFromZero));
        var pad = target - (english.Length + 2);
        if (pad == 1)
        {
            sb.Append('~');
        }
        else if (pad > 1)
        {
            sb.Append(' ');
            for (var k = 0; k < pad - 1; k++)
            {
                sb.Append(Filler[k % Filler.Length]);
            }
        }

        sb.Append(']');
        return sb.ToString();
    }
}

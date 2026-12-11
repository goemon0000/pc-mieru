using System.Globalization;

namespace PcMieru.Checks.SystemInfo;

internal static class WmiUtc
{
    private const string DateFormat = "yyyyMMddHHmmss.ffffff";

    public static DateTime? Parse(object? raw)
    {
        if (raw is not string text || text.Length != 25 || text[21] is not ('+' or '-') ||
            !DateTime.TryParseExact(text.AsSpan(0, 21), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            !int.TryParse(text.AsSpan(22), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            return null;
        }
        var ticks = date.Ticks + (text[21] == '+' ? -minutes : minutes) * TimeSpan.TicksPerMinute;
        return ticks >= 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : null;
    }

    public static string Literal(DateTime utc)
    {
        // Both half-open endpoints round upward to the next representable CIM timestamp.
        var remainder = utc.Ticks % TimeSpan.TicksPerMicrosecond;
        var rounded = remainder == 0 ? utc : utc.AddTicks(TimeSpan.TicksPerMicrosecond - remainder);
        return rounded.ToString(DateFormat, CultureInfo.InvariantCulture) + "+000";
    }
}

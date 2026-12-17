using System.Globalization;

namespace PcMieru.Core;

/// <summary>
/// Seconds as they are written inside a failure sentence. Always the invariant culture: the text is machine-read and goes into
/// reports and logs, so a PC set to de-DE must not write "1,5 s".
/// </summary>
internal static class DurationText
{
    /// <summary>The length of a wait, one decimal at most: 1.5 s is "1.5", 3 s is "3".</summary>
    public static string Seconds(TimeSpan duration) =>
        duration.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>A countdown rounded up to whole seconds, for "trying again in N s".</summary>
    public static string WholeSecondsUp(double seconds) =>
        Math.Ceiling(seconds).ToString("0", CultureInfo.InvariantCulture);
}

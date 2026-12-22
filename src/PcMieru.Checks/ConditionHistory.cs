using System.Globalization;
using System.Text.RegularExpressions;
using PcMieru.Core.Resale;

namespace PcMieru.Checks;

/// <summary>The saved checks in the form of pcm-condition/1. Shared by the command line and the window.</summary>
public static partial class ConditionHistory
{
    /// <param name="Unread">Some records exist that could not be used. The caller must say so.</param>
    public readonly record struct Reading(IReadOnlyList<ConditionCheck> Checks, bool Unread);

    public static async Task<Reading> ReadAsync(IReadOnlyCheckHistory history, CancellationToken ct)
    {
        var checks = new List<ConditionCheck>();
        try
        {
            var page = await history.ListAsync(new(null, 64), ct).ConfigureAwait(false);
            var unread = page.Warnings.Count > 0;
            foreach (var entry in page.Entries)
            {
                var read = await history.GetAsync(entry.RunId, ct).ConfigureAwait(false);
                if (read.Result is { } result && Convert(result) is { } check)
                {
                    checks.Add(check);
                }
                else
                {
                    unread = true;
                }
            }

            return new(checks, unread);
        }
        catch (CheckHistoryFolderException)
        {
            return new(checks, true);
        }
    }

    /// <summary>Null when the record cannot be stated truthfully: an unknown app name, or a clock that was set back during the run.</summary>
    internal static ConditionCheck? Convert(CheckResult result)
    {
        var app = AppPattern().Match(result.App);
        var seconds = (result.EndedAtUtc - result.StartedAtUtc).TotalSeconds;
        return !app.Success || seconds < 0 ? null
            : new(result.Kind.ToString().ToLowerInvariant(), result.Outcome.ToString().ToLowerInvariant(),
                result.Verdict.ToString().ToLowerInvariant(), result.EndedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                seconds, app.Groups[1].Value);
    }

    [GeneratedRegex(@"^PCMieru ([0-9]+\.[0-9]+\.[0-9]+(?:[-.][A-Za-z0-9.-]+)?)$")]
    private static partial Regex AppPattern();
}

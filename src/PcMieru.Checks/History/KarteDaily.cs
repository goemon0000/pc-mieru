using System.Globalization;
using PcMieru.Core.Karte;

namespace PcMieru.Checks;

public enum KarteDailyOutcome
{
    /// <summary>Today is done already: tried before, or a record of today exists.</summary>
    NotDue,

    /// <summary>Another PC Mieru is making it at this moment.</summary>
    Elsewhere,
    Saved,
    Failed,
}

/// <param name="Code">For <see cref="KarteDailyOutcome.Failed"/>: a <see cref="CheckSaveFailureCodes"/> value, or "measure" when the reading failed.</param>
public sealed record KarteDailyResult(KarteDailyOutcome Outcome, string? Code = null);

/// <summary>
/// The rule of the once-a-day record (docs/SPEC-RESALE.md §9): one try per day by the clock of this PC, none when a record of the day exists,
/// and none again after the user deleted it. The caller decides whether the setting is on and when the time has come.
/// </summary>
public static class KarteDaily
{
    public const string MeasureFailed = "measure";

    /// <summary>A day in the form it is remembered in.</summary>
    public static string DayText(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <param name="lastTried">What <paramref name="remember"/> was given last, or null.</param>
    /// <param name="remember">Keeps the day. It is called before the measurement, so a failure is not tried again that day.</param>
    public static async Task<KarteDailyResult> RunAsync(IKarteStore store, string? lastTried, DateOnly today, Action<string> remember,
        Func<CancellationToken, Task<KarteDocument>> measure, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(remember);
        ArgumentNullException.ThrowIfNull(measure);
        if (lastTried == DayText(today))
        {
            return new(KarteDailyOutcome.NotDue);
        }

        using var entered = store.TryEnterDaily();
        if (entered is null)
        {
            return new(KarteDailyOutcome.Elsewhere);
        }

        bool done;
        try
        {
            done = store.HasRecordOn(today);
        }
        catch (CheckHistoryFolderException ex)
        {
            remember(DayText(today));
            return new(KarteDailyOutcome.Failed, ex.InnerException is UnauthorizedAccessException ? CheckSaveFailureCodes.AccessDenied : CheckSaveFailureCodes.IoError);
        }

        remember(DayText(today));
        if (done)
        {
            return new(KarteDailyOutcome.NotDue);
        }

        KarteDocument record;
        try
        {
            record = await measure(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            return new(KarteDailyOutcome.Failed, MeasureFailed);
        }

        var saved = await store.SaveAsync(record).ConfigureAwait(false);
        return saved.Status == CheckSaveStatus.Saved ? new(KarteDailyOutcome.Saved) : new(KarteDailyOutcome.Failed, saved.FailureCode);
    }
}

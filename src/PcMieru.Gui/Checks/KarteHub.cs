using PcMieru.Checks;
using PcMieru.Core.Karte;

namespace PcMieru.Gui;

/// <summary>What the last attempt to make a record came to. The tab puts it into words, so a change of language changes it too.</summary>
/// <param name="Record">The record that was saved, or null.</param>
/// <param name="Failure">Why it was not saved (see <see cref="KarteText.NotSaved"/>), or null.</param>
/// <param name="Automatic">It was the once-a-day record.</param>
internal sealed record KarteAttempt(KarteDocument? Record, string? Failure, bool Automatic);

/// <summary>
/// Makes the records of the 「カルテ」 tab (docs/SPEC-RESALE.md §9): when the button asks, and at most once a day after the start when the setting is
/// on. One measurement, one file, and nothing stays running. It lives on the UI thread; the measurement and the files are on workers.
/// </summary>
internal sealed class KarteHub : IDisposable
{
    public const string DailyKey = "karte.daily";
    public const string LastDailyKey = "karte.lastDaily";

    /// <summary>How long after the start the once-a-day record is made: the first screens have been read by then.</summary>
    public static readonly TimeSpan DailyDelay = TimeSpan.FromSeconds(20);

    private readonly GuiSettings _settings;
    private readonly Func<bool, CancellationToken, Task<KarteDocument>> _measure;
    private readonly Func<DateTime> _clock;
    private readonly CancellationTokenSource _stop = new();

    /// <param name="measure">Takes one measurement; true for the automatic record.</param>
    /// <param name="sample">The app shows sample data: nothing is ever recorded.</param>
    /// <param name="clock">The time in UTC.</param>
    public KarteHub(IKarteStore store, GuiSettings settings, Func<bool, CancellationToken, Task<KarteDocument>> measure, bool sample, Func<DateTime> clock)
    {
        Store = store;
        _settings = settings;
        _measure = measure;
        IsSample = sample;
        _clock = clock;
    }

    public IKarteStore Store { get; }

    public bool IsSample { get; }

    /// <summary>A record is being made now.</summary>
    public bool Busy { get; private set; }

    public KarteAttempt? Last { get; private set; }

    /// <summary>A record was started or has ended (on the UI thread).</summary>
    public event Action? Changed;

    /// <summary>「PCミエルを開いた日に 1 回記録する」. Off until the owner turns it on.</summary>
    public bool Daily
    {
        get => _settings.GetBool(DailyKey, false);
        set
        {
            _settings.SetBool(DailyKey, value);
            _settings.TrySave();
        }
    }

    /// <summary>The button. Nothing happens while another record is being made, or with sample data.</summary>
    public async Task RecordAsync()
    {
        if (Busy || IsSample)
        {
            return;
        }

        KarteDocument? made = null;
        await RunAsync(false, async ct =>
        {
            KarteDocument record;
            try
            {
                record = await _measure(false, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                return new KarteAttempt(null, KarteDaily.MeasureFailed, false);
            }

            var saved = await Store.SaveAsync(record).ConfigureAwait(false);
            if (saved.Status != CheckSaveStatus.Saved)
            {
                return new KarteAttempt(null, saved.FailureCode ?? string.Empty, false);
            }

            made = record;
            return new KarteAttempt(record, null, false);
        }).ConfigureAwait(true);

        // Also while the setting is off: it can be turned on later today, after this record was deleted.
        if (made is not null)
        {
            Remember(KarteDaily.DayText(DayOf(made.MeasuredAt())));
        }
    }

    /// <summary>The once-a-day record: it waits, then makes one if the setting is still on and this day has none. It never throws.</summary>
    public async Task RunDailyAsync(Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        if (IsSample || !Daily || _settings.GetValue(LastDailyKey) == KarteDaily.DayText(Today()))
        {
            return;
        }

        try
        {
            await (wait ?? Task.Delay)(DailyDelay, _stop.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (Busy || !Daily || _stop.IsCancellationRequested)
        {
            return;
        }

        var (last, today, ui) = (_settings.GetValue(LastDailyKey), Today(), SynchronizationContext.Current);
        await RunAsync(true, async ct =>
        {
            KarteDocument? made = null;
            var result = await KarteDaily.RunAsync(Store, last, today, day => OnUi(ui, () => Remember(day)),
                async token => made = await _measure(true, token).ConfigureAwait(false), ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                KarteDailyOutcome.Saved => new KarteAttempt(made, null, true),
                KarteDailyOutcome.Failed => new KarteAttempt(null, result.Code ?? string.Empty, true),
                _ => null,
            };
        }).ConfigureAwait(true);
    }

    /// <summary>The window is closing: a measurement that is still running is let go. A write that has begun ends by itself.</summary>
    public void Dispose() => _stop.Cancel();

    private DateOnly Today() => DayOf(new DateTimeOffset(_clock(), TimeSpan.Zero));

    private static DateOnly DayOf(DateTimeOffset time) => DateOnly.FromDateTime(time.ToLocalTime().DateTime);

    private void Remember(string day)
    {
        _settings.SetValue(LastDailyKey, day);
        _settings.TrySave();
    }

    // The settings are not made for two threads.
    private static void OnUi(SynchronizationContext? ui, Action work)
    {
        if (ui is null)
        {
            work();
        }
        else
        {
            ui.Post(_ => work(), null);
        }
    }

    private async Task RunAsync(bool automatic, Func<CancellationToken, Task<KarteAttempt?>> work)
    {
        Busy = true;
        Changed?.Invoke();
        var attempt = Last;
        try
        {
            attempt = await Task.Run(() => work(_stop.Token)).ConfigureAwait(true) ?? Last;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            attempt = new KarteAttempt(null, string.Empty, automatic);
        }
        finally
        {
            Busy = false;
        }

        Last = attempt;
        if (!_stop.IsCancellationRequested)
        {
            Changed?.Invoke();
        }
    }
}

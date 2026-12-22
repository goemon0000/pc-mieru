using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PcMieru.Core.Karte;
using PcMieru.Core.Resale;

namespace PcMieru.Checks;

/// <summary>What the karte folder holds (docs/SPEC-RESALE.md §9).</summary>
/// <param name="Records">The readable records, newest first.</param>
/// <param name="Warnings">What could not be read, one line per reason, with the codes of the check history.</param>
/// <param name="NotRead">Records beyond the newest <see cref="KarteStore.MaxRead"/>, which were not read.</param>
/// <param name="FileNames">Every file "delete all" would remove: records, unreadable files, files moved aside, leftovers of a write.</param>
public sealed record KarteListing(IReadOnlyList<KarteDocument> Records, IReadOnlyList<CheckHistoryWarning> Warnings, int NotRead, IReadOnlyList<string> FileNames)
{
    public int Files => FileNames.Count;
}

/// <summary>Files deleted, and files that could not be (held by another process, or no permission).</summary>
public sealed record KarteDeletion(int Deleted, int Failed);

/// <summary>The records of one's own PC. The app uses <see cref="KarteStore"/>; with sample data it uses one that touches no disk.</summary>
public interface IKarteStore
{
    /// <param name="moveCorruptAside">True: a corrupt file is renamed and stays in the folder. False: nothing is written at all.</param>
    /// <exception cref="CheckHistoryFolderException">The folder is there and cannot be opened. A folder that is not there is an empty listing.</exception>
    Task<KarteListing> ListAsync(bool moveCorruptAside, CancellationToken ct);

    Task<CheckSaveState> SaveAsync(KarteDocument record);

    /// <summary>Deletes this one record. One that is already gone counts as neither deleted nor failed.</summary>
    Task<KarteDeletion> DeleteAsync(KarteDocument record);

    /// <summary>Deletes the files of this listing, whose number the user has confirmed. What came after it stays.</summary>
    Task<KarteDeletion> DeleteAllAsync(KarteListing confirmed);

    /// <summary>Whether a record of this day exists, by the clock of this PC. It looks at the file names only.</summary>
    bool HasRecordOn(DateOnly day);

    /// <summary>The right to make today's automatic record: null when another PC Mieru on this desktop is making it now.</summary>
    IDisposable? TryEnterDaily();
}

/// <summary>
/// The records in <c>%LOCALAPPDATA%\PCMieru\karte</c>, one file each, never rewritten. The write, the move of a corrupt file and the reading of
/// the folder are those of the check history (<see cref="HistoryFileWriter"/>, <see cref="CheckHistoryScanner"/>).
/// </summary>
public sealed class KarteStore : IKarteStore
{
    /// <summary>Beyond this many files a save deletes older ones, but never the last record of a month.</summary>
    public const int KeepRecords = 1200;

    public const int MaxRead = 2000;

    private const string Kind = "karte";

    private readonly CheckHistoryStoreOptions _options;
    private readonly CheckHistoryScanner _scanner;
    private readonly HistoryFileWriter _writer;
    private readonly TimeZoneInfo _zone;

    /// <summary>A store on this folder (created at the first save). The default folder is <see cref="DefaultRoot"/>.</summary>
    public KarteStore(string root)
        : this(root, new CheckHistoryStoreOptions())
    {
    }

    internal KarteStore(string root, CheckHistoryStoreOptions options, TimeZoneInfo? zone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _scanner = new CheckHistoryScanner(options.Files, root);
        _writer = new HistoryFileWriter(root, options);
        _zone = zone ?? TimeZoneInfo.Local;
    }

    /// <summary><c>%LOCALAPPDATA%\PCMieru\karte</c>. Only computes the path; nothing is created or read.</summary>
    public static string DefaultRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCMieru", Kind);

    public string Root => _scanner.Root;

    public Task<KarteListing> ListAsync(bool moveCorruptAside, CancellationToken ct) => Task.Run(() => List(moveCorruptAside, ct), ct);

    public Task<CheckSaveState> SaveAsync(KarteDocument record) => Task.Run(() => Save(record));

    public Task<KarteDeletion> DeleteAsync(KarteDocument record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Task.Run(() => Delete([NameOf(record)]));
    }

    public Task<KarteDeletion> DeleteAllAsync(KarteListing confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        return Task.Run(() =>
        {
            _scanner.ListFiles(); // a folder that cannot be opened is said as such, not as so many files that failed
            return Delete(confirmed.FileNames.Where(IsKarteFile));
        });
    }

    public bool HasRecordOn(DateOnly day) =>
        CheckHistoryScanner.Candidates(_scanner.ListFiles(), Kind).Any(f => DateOnly.FromDateTime(LocalTime(f)) == day);

    public IDisposable? TryEnterDaily()
    {
        // One name per folder. A semaphore and not a mutex: it is released on whatever thread the measurement ends on. When its process
        // dies the handle closes and the object goes with it.
        var folder = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(Root).ToUpperInvariant())))[..16];
        var gate = new Semaphore(1, 1, $@"Local\PCMieru.Karte.Daily.{folder}");
        if (gate.WaitOne(0))
        {
            return new Entered(gate);
        }

        gate.Dispose();
        return null;
    }

    private sealed class Entered(Semaphore gate) : IDisposable
    {
        private Semaphore? _gate = gate;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _gate, null) is { } held)
            {
                held.Release();
                held.Dispose();
            }
        }
    }

    private KarteListing List(bool moveCorruptAside, CancellationToken ct)
    {
        var entries = _scanner.ListFiles();
        var names = CheckHistoryScanner.Candidates(entries, Kind);
        var records = new List<KarteDocument>();
        var problems = new List<CheckHistoryProblem>();
        foreach (var name in names.Take(MaxRead))
        {
            ct.ThrowIfCancellationRequested();
            var (outcome, record) = Read(name);
            if (record is not null)
            {
                records.Add(record);
            }
            else if (CheckHistoryScanner.Problem(name, outcome, moveCorruptAside ? f => _writer.Quarantine(f.Name) : null) is { } problem)
            {
                problems.Add(problem);
            }
        }

        // A file that was moved aside above has another name now.
        var files = moveCorruptAside && problems.Count > 0 ? _scanner.ListFiles() : entries;
        return new(records, CheckHistoryScanner.Warnings(problems), Math.Max(0, names.Count - MaxRead), [.. files.Select(f => f.Name).Where(IsKarteFile)]);
    }

    // The file is as untrusted as one from somebody else: size, form, ranges and private text are checked before anything is used.
    private (HistoryFileOutcome Outcome, KarteDocument? Record) Read(HistoryFileName name, string? path = null)
    {
        if (CheckHistoryScanner.ReadBytes(_options.Files, path ?? _scanner.PathOf(name), KarteImporter.MaxBytes, out var bytes) is { } problem)
        {
            return (problem, null);
        }

        try
        {
            var record = KarteImporter.Import(bytes, _options.Time.GetUtcNow());
            return CheckTime.FileStamp(record.MeasuredAt()) != name.Stamp ? (Bad(CheckHistoryReasons.NameTimeMismatch), null)
                : record.Id != name.Id ? (Bad(CheckHistoryReasons.NameIdMismatch), null)
                : (new HistoryFileOutcome(HistoryFileState.Valid, string.Empty, null), record);
        }
        catch (ResaleImportException ex)
        {
            return (ex.Code == ResaleErrorCode.FutureFormat
                ? new(HistoryFileState.FutureVersion, CheckHistoryReasons.FutureFormat, null)
                : Bad(CheckHistoryReasons.InvalidContent), null);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            // A fault in the reader is not proof that the file is bad: keep it, and say so.
            return (new(HistoryFileState.ReadFailed, CheckHistoryReasons.ReaderError, null), null);
        }

        static HistoryFileOutcome Bad(string reason) => new(HistoryFileState.Unreadable, reason, null);
    }

    private CheckSaveState Save(KarteDocument? record)
    {
        byte[] bytes;
        string name;
        try
        {
            ArgumentNullException.ThrowIfNull(record);
            bytes = KarteImporter.Export(record);
            name = NameOf(record);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return CheckSaveState.Failed(CheckSaveFailureCodes.InvalidResult, ex is ResaleImportException bad ? bad.Code.ToString() : HistoryFileWriter.Describe(ex));
        }

        var saved = _writer.Commit(name, bytes);
        if (saved.Status == CheckSaveStatus.Saved)
        {
            // Never a failure of the save: the record is on the disk, and the next save tries again.
            CheckHistoryStore.Guard(CleanStaleTemps);
            CheckHistoryStore.Guard(() => ApplyRetention(name));
        }

        return saved;
    }

    /// <summary>
    /// Deletes the oldest records beyond <see cref="KeepRecords"/>, except the one of each month the table shows (the last with a trusted
    /// clock, or the last readable one when no clock was right) and <paramref name="keepName"/>. A file that does not read as a record now is left for the listing to report.
    /// </summary>
    internal void ApplyRetention(string? keepName = null, int keep = KeepRecords)
    {
        var names = CheckHistoryScanner.Candidates(_scanner.ListFiles(), Kind);
        var excess = names.Count - keep;
        foreach (var month in names.GroupBy(n => (LocalTime(n).Year, LocalTime(n).Month)).OrderBy(g => g.Key))
        {
            if (excess <= 0)
            {
                return;
            }

            if (month.Count() == 1)
            {
                continue;
            }

            // The table breaks a tie of two records of one millisecond by the larger number, so the order here is the same.
            var newestFirst = month.OrderByDescending(n => n.Stamp, StringComparer.Ordinal).ThenByDescending(n => n.Id, StringComparer.Ordinal).ToArray();
            var readable = newestFirst.Select(n => (n.Name, Read(n).Record?.Condition.ClockTrusted)).Where(n => n.ClockTrusted is not null).ToArray();
            var kept = readable.Where(n => n.ClockTrusted is true).Concat(readable).Select(n => n.Name).FirstOrDefault();
            foreach (var (name, _) in readable.Reverse())
            {
                if (excess > 0 && name != kept && name != keepName)
                {
                    excess -= Delete([name]).Deleted;
                }
            }
        }
    }

    /// <summary>A write that was cut off: after an hour a complete one becomes its record, anything else is deleted (as in the check history).</summary>
    internal void CleanStaleTemps()
    {
        var now = _options.Time.GetUtcNow().UtcDateTime;
        foreach (var entry in _scanner.ListFiles())
        {
            if (!CheckHistoryNames.TryParseTemp(entry.Name, out var final, Kind) || now - entry.LastWriteUtc < _options.TempMaxAge)
            {
                continue;
            }

            var temp = Path.Combine(Root, entry.Name);
            var (outcome, record) = Read(final, temp);
            if (record is not null && !_writer.SafeExists(_scanner.PathOf(final)))
            {
                CheckHistoryStore.Guard(() => _writer.MoveDurably(temp, _scanner.PathOf(final)));
            }
            else if (record is not null || outcome.State == HistoryFileState.Unreadable)
            {
                Delete([entry.Name]);
            }
        }
    }

    private KarteDeletion Delete(IEnumerable<string> names)
    {
        var deleted = 0;
        var failed = 0;
        foreach (var name in names.ToArray())
        {
            var path = Path.Combine(Root, name);
            try
            {
                if (_options.Files.Exists(path))
                {
                    _options.Files.Delete(path);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Another process was faster.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return new(deleted, failed);
    }

    private static bool IsKarteFile(string name) =>
        (CheckHistoryNames.TryParse(name, out var file) || CheckHistoryNames.TryParseBad(name, out file)) && file.Kind == Kind
        || CheckHistoryNames.TryParseTemp(name, out _, Kind);

    private static string NameOf(KarteDocument record) => $"{Kind}-{CheckTime.FileStamp(record.MeasuredAt())}-{record.Id}.json";

    // A name can have the right shape and still be no date (month 13): such a file is corrupt, and it only must not stop the others.
    private DateTime LocalTime(HistoryFileName file) =>
        DateTimeOffset.TryParseExact(file.Stamp, "yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? TimeZoneInfo.ConvertTime(time, _zone).DateTime
            : DateTime.MinValue;
}

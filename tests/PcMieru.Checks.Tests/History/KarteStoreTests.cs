using System.Diagnostics;
using System.Text;
using PcMieru.Core.Karte;
using PcMieru.TestSupport;

namespace PcMieru.Checks.Tests;

/// <summary>The folder of the monthly log: the write, what cannot be read, two processes, retention and deletion.</summary>
public class KarteStoreTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.CreateCustomTimeZone("test+9", TimeSpan.FromHours(9), "test+9", "test+9");

    private static KarteStore Store(string root, ICheckHistoryFileSystem? files = null, TimeProvider? time = null) =>
        new(root, new CheckHistoryStoreOptions
        {
            Files = files ?? PhysicalHistoryFileSystem.Instance, Time = time ?? new FakeTime(Kit.Now), ProcessId = Kit.Pid, Sleep = _ => { }
        }, Tokyo);

    private static KarteDocument At(DateTimeOffset time) => KarteSamples.Record(time, KarteSamples.Drive("Sample A", 100));

    private static string NameOf(KarteDocument record) => $"karte-{Kit.Stamp(record.MeasuredAt())}-{record.Id}.json";

    private static async Task<KarteDocument> Saved(KarteStore store, DateTimeOffset time)
    {
        var record = At(time);
        Assert.Equal(CheckSaveStatus.Saved, (await store.SaveAsync(record)).Status);
        return record;
    }

    private static string[] Lines(KarteListing listing) => [.. listing.Warnings.Select(w => $"{w.Code}={w.Count}")];

    [Fact]
    public async Task A_record_is_saved_under_its_own_name_and_reads_back()
    {
        using var temp = new TempRoot();
        var root = Path.Combine(temp.Path, "karte");
        var store = Store(root);
        Assert.Empty((await store.ListAsync(true, default)).Records);
        Assert.False(Directory.Exists(root)); // looking makes no folder

        var older = await Saved(store, Kit.Now.AddDays(-40));
        var newer = await Saved(store, Kit.Now.AddDays(-1));

        Assert.Equal(new[] { NameOf(older), NameOf(newer) }.Order(StringComparer.Ordinal), Kit.Names(root));
        var listing = await store.ListAsync(true, default);
        Assert.Equal([newer.Id, older.Id], listing.Records.Select(r => r.Id));
        Assert.Equal((0, 2), (listing.NotRead, listing.Files));
        Assert.Equal(Kit.Names(root), listing.FileNames.Order(StringComparer.Ordinal));
        Assert.Empty(listing.Warnings);
        Assert.Equal(CheckSaveFailureCodes.AlreadyExists, (await store.SaveAsync(newer)).FailureCode);
    }

    [Fact]
    public async Task Corrupt_files_are_moved_aside_only_when_asked_and_the_others_still_show()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        var good = await Saved(store, Kit.Now.AddDays(-1));
        var text = Encoding.UTF8.GetString(KarteImporter.Export(At(Kit.Now.AddDays(-2))));
        Kit.PutText(temp.Path, NameOf(At(Kit.Now.AddDays(-3))), "{ broken");
        Kit.PutText(temp.Path, NameOf(At(Kit.Now.AddDays(-4))), text); // another record's content under this name
        Kit.PutText(temp.Path, NameOf(At(Kit.Now.AddDays(-5))), new string(' ', KarteImporter.MaxBytes + 1));
        Kit.PutText(temp.Path, $"karte-20261399T999999999Z-{Guid.NewGuid():N}.json", text); // the shape of a name, and no date
        Kit.PutText(temp.Path, "notes.txt", "mine");
        var before = Kit.Snapshot(temp.Path);

        var looked = await store.ListAsync(false, default);
        Assert.Equal(good.Id, Assert.Single(looked.Records).Id);
        Assert.Equal(["history_unreadable=4"], Lines(looked));
        Assert.Equal(before, Kit.Snapshot(temp.Path));

        var moved = await store.ListAsync(true, default);
        Assert.Equal(good.Id, Assert.Single(moved.Records).Id);
        Assert.Contains("history_quarantined=4", Lines(moved));
        Assert.Equal(4, Kit.Names(temp.Path).Count(n => n.Contains(".bad", StringComparison.Ordinal)));
        Assert.Contains("notes.txt", Kit.Names(temp.Path));
        Assert.Equal(5, moved.Files);
        Assert.Equal(Kit.Names(temp.Path).Where(n => n != "notes.txt"), moved.FileNames.Order(StringComparer.Ordinal)); // by the names they have now
    }

    [Fact]
    public async Task A_record_of_a_newer_version_is_left_where_it_is()
    {
        using var temp = new TempRoot();
        var record = At(Kit.Now.AddDays(-1));
        var text = Encoding.UTF8.GetString(KarteImporter.Export(record)).Replace("pcm-karte/1", "pcm-karte/2", StringComparison.Ordinal);
        Kit.PutText(temp.Path, NameOf(record), text);
        var before = Kit.Snapshot(temp.Path);

        var listing = await Store(temp.Path).ListAsync(true, default);
        Assert.Empty(listing.Records);
        Assert.Equal(["history_future_format=1"], Lines(listing));
        Assert.Equal(before, Kit.Snapshot(temp.Path));
    }

    [Fact]
    public async Task A_file_in_use_or_without_permission_is_reported_and_never_moved()
    {
        using var temp = new TempRoot();
        var files = new FaultFileSystem();
        var store = Store(temp.Path, files);
        await Saved(store, Kit.Now.AddDays(-1));
        foreach (var (fault, line) in new (Exception, string)[] { (Kit.SharingViolation(), "history_locked=1"), (new UnauthorizedAccessException(), "history_access_denied=1") })
        {
            files.ReadFault = _ => fault;
            var listing = await store.ListAsync(true, default);
            Assert.Empty(listing.Records);
            Assert.Equal([line], Lines(listing));
        }

        Assert.Equal(1, files.Count("move ")); // the save itself
    }

    [Fact]
    public async Task No_permission_is_an_answer_for_the_folder_the_save_and_the_deletion()
    {
        using var temp = new TempRoot();
        var files = new FaultFileSystem();
        var store = Store(temp.Path, files);
        var kept = await Saved(store, Kit.Now.AddDays(-1));
        var listing = await store.ListAsync(false, default);

        files.CreateNewFault = _ => new UnauthorizedAccessException();
        Assert.Equal(CheckSaveFailureCodes.AccessDenied, (await store.SaveAsync(At(Kit.Now))).FailureCode);
        files.CreateNewFault = null;
        files.WriteFault = _ => Kit.DiskFull();
        Assert.Equal(CheckSaveFailureCodes.DiskFull, (await store.SaveAsync(At(Kit.Now))).FailureCode);
        files.WriteFault = null;
        files.DeleteFault = _ => new UnauthorizedAccessException();
        Assert.Equal(new KarteDeletion(0, 1), await store.DeleteAsync(kept));
        Assert.Equal(new KarteDeletion(0, 1), await store.DeleteAllAsync(listing));
        files.ListFault = _ => new UnauthorizedAccessException();
        await Assert.ThrowsAsync<CheckHistoryFolderException>(() => store.ListAsync(true, default));
        Assert.Equal([NameOf(kept)], Kit.Names(temp.Path).Where(n => n.EndsWith(".json", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Deleting_one_leaves_the_rest_and_deleting_all_leaves_only_what_is_not_ours()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        var one = await Saved(store, Kit.Now.AddDays(-1));
        var two = await Saved(store, Kit.Now.AddDays(-2));
        Assert.Equal(new KarteDeletion(1, 0), await store.DeleteAsync(one));
        Assert.Equal(new KarteDeletion(0, 0), await store.DeleteAsync(one));
        Assert.Equal([NameOf(two)], Kit.Names(temp.Path));

        Kit.PutText(temp.Path, NameOf(At(Kit.Now.AddDays(-3))), "broken");
        await store.ListAsync(true, default);
        Kit.PutText(temp.Path, NameOf(At(Kit.Now.AddDays(-4))) + $".pcmtmp-{Kit.Pid}-00000001.tmp", "cut off");
        var check = Kit.Put(temp.Path, Kit.Make(CheckKind.Cpu, Kit.Now.AddHours(-1)));
        Kit.PutText(temp.Path, "notes.txt", "mine");
        var listing = await store.ListAsync(false, default);
        Assert.Equal(3, listing.Files);
        Assert.Equal(new KarteDeletion(3, 0), await store.DeleteAllAsync(listing));
        Assert.Equal(new[] { Path.GetFileName(check), "notes.txt" }.Order(StringComparer.Ordinal), Kit.Names(temp.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Deleting_all_deletes_what_was_counted_in_the_question_and_not_a_record_that_came_after_it()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        await Saved(store, Kit.Now.AddDays(-2));
        await Saved(store, Kit.Now.AddDays(-1));
        var confirmed = await store.ListAsync(true, default);
        var later = await Saved(store, Kit.Now);

        Assert.Equal(new KarteDeletion(confirmed.Files, 0), await store.DeleteAllAsync(confirmed));
        Assert.Equal([NameOf(later)], Kit.Names(temp.Path));
    }

    [Fact]
    public async Task Retention_deletes_the_oldest_and_never_the_record_that_stands_for_a_month()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        var records = new List<KarteDocument>();
        foreach (var day in new[] { 80, 79, 78, 45, 44, 3, 2, 1 })
        {
            records.Add(await Saved(store, Kit.Now.AddDays(-day)));
        }

        // The last of the first month has a clock that cannot be trusted, so the one before it stands for the month.
        var untrusted = KarteSamples.Record(Kit.Now.AddDays(-77), [KarteSamples.Drive("Sample A", 1)], [], trusted: false);
        await store.SaveAsync(untrusted);
        var table = KarteTable.Build((await store.ListAsync(false, default)).Records, Tokyo);

        store.ApplyRetention(keep: 5);
        var left = (await store.ListAsync(false, default)).Records.Select(r => r.Id).ToArray();
        Assert.Equal(5, left.Length);
        Assert.Contains(records[2].Id, left);
        Assert.DoesNotContain(untrusted.Id, left);

        store.ApplyRetention(keep: 1);
        var last = (await store.ListAsync(false, default)).Records;
        Assert.Equal(3, last.Count);
        Assert.Equal(table.Lines[0].Rows.Select(r => r.MeasuredAt), KarteTable.Build(last, Tokyo).Lines[0].Rows.Select(r => r.MeasuredAt));
    }

    [Fact]
    public async Task A_month_whose_clock_was_never_right_keeps_its_newest_readable_record_and_every_file_is_read_once()
    {
        using var temp = new TempRoot();
        var files = new FaultFileSystem();
        var store = Store(temp.Path, files);
        var records = new[] { 80, 79, 78 }.Select(day => KarteSamples.Record(Kit.Now.AddDays(-day), [KarteSamples.Drive("Sample A", 1)], [], trusted: false)).ToArray();
        foreach (var record in records)
        {
            Assert.Equal(CheckSaveStatus.Saved, (await store.SaveAsync(record)).Status);
        }

        var broken = NameOf(At(Kit.Now.AddDays(-77)));
        Kit.PutText(temp.Path, broken, "{ broken"); // the newest of the month, and no record
        var before = files.Count("read ");

        store.ApplyRetention(keep: 1);

        Assert.Equal(4, files.Count("read ") - before);
        Assert.Equal(new[] { NameOf(records[2]), broken }.Order(StringComparer.Ordinal), Kit.Names(temp.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_write_that_was_cut_off_is_finished_or_removed_after_an_hour_and_not_before()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        var whole = At(Kit.Now.AddDays(-1));
        Kit.PutText(temp.Path, NameOf(whole) + $".pcmtmp-{Kit.Pid}-00000001.tmp", Encoding.UTF8.GetString(KarteImporter.Export(whole)));
        Kit.PutText(temp.Path, NameOf(At(Kit.Now.AddDays(-2))) + $".pcmtmp-{Kit.Pid}-00000002.tmp", "{ cut");
        var paths = Directory.GetFiles(temp.Path);
        Array.ForEach(paths, p => Kit.SetAge(p, Kit.Now.AddMinutes(-10)));
        store.CleanStaleTemps();
        Assert.Equal(2, Kit.Names(temp.Path).Length);

        Array.ForEach(paths, p => Kit.SetAge(p, Kit.Now.AddHours(-3)));
        store.CleanStaleTemps();
        Assert.Equal([NameOf(whole)], Kit.Names(temp.Path));
    }

    [Fact]
    public async Task Two_stores_saving_at_once_lose_nothing()
    {
        using var temp = new TempRoot();
        var clock = Kit.RealClock();
        KarteStore[] stores = [Store(temp.Path, time: clock), Store(temp.Path, time: clock)];
        var states = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => stores[i % 2].SaveAsync(At(clock.Now.AddMinutes(-i)))));
        Assert.All(states, s => Assert.Equal(CheckSaveStatus.Saved, s.Status));
        var listing = await stores[0].ListAsync(true, default);
        Assert.Equal(40, listing.Records.Count);
        Assert.Empty(listing.Warnings);
    }

    [Fact]
    public async Task The_day_of_a_record_is_that_of_the_clock_of_this_pc()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        await Saved(store, new DateTimeOffset(2026, 11, 19, 15, 0, 0, TimeSpan.Zero)); // midnight in Tokyo
        Assert.True(store.HasRecordOn(new DateOnly(2026, 11, 20)));
        Assert.False(store.HasRecordOn(new DateOnly(2026, 11, 19)));
    }

    // ---- once a day ----

    private sealed class Day(KarteStore store)
    {
        public string? Remembered { get; set; }

        public int Measured { get; private set; }

        public Exception? Fault { get; set; }

        public Task<KarteDailyResult> RunAsync(DateOnly today) => KarteDaily.RunAsync(store, Remembered, today, d => Remembered = d, _ =>
        {
            Measured++;
            Assert.Equal(KarteDaily.DayText(today), Remembered); // kept before the reading, so a crash in it is not repeated all day
            return Fault is null
                ? Task.FromResult(At(new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.FromHours(9))))
                : Task.FromException<KarteDocument>(Fault);
        });
    }

    [Fact]
    public async Task One_record_a_day_and_none_again_after_it_was_deleted()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        var day = new Day(store);
        var today = new DateOnly(2026, 11, 20);
        Assert.Equal(KarteDailyOutcome.Saved, (await day.RunAsync(today)).Outcome);
        Assert.Equal(KarteDailyOutcome.NotDue, (await day.RunAsync(today)).Outcome);
        await store.DeleteAllAsync(await store.ListAsync(false, default));
        Assert.Equal(KarteDailyOutcome.NotDue, (await day.RunAsync(today)).Outcome);
        Assert.Equal(1, day.Measured);
        Assert.Equal(KarteDailyOutcome.Saved, (await day.RunAsync(today.AddDays(1))).Outcome);

        day.Remembered = null; // the settings were lost: the record of the day itself is enough
        Assert.Equal(KarteDailyOutcome.NotDue, (await day.RunAsync(today.AddDays(1))).Outcome);
        Assert.Equal(2, day.Measured);
    }

    [Fact]
    public async Task A_failure_is_told_and_not_tried_again_that_day()
    {
        using var temp = new TempRoot();
        var files = new FaultFileSystem();
        var day = new Day(Store(temp.Path, files)) { Fault = new InvalidOperationException("no") };
        var today = new DateOnly(2026, 11, 20);
        Assert.Equal(new KarteDailyResult(KarteDailyOutcome.Failed, KarteDaily.MeasureFailed), await day.RunAsync(today));
        Assert.Equal(KarteDailyOutcome.NotDue, (await day.RunAsync(today)).Outcome);

        day.Fault = null;
        files.CreateNewFault = _ => new UnauthorizedAccessException();
        Assert.Equal(new KarteDailyResult(KarteDailyOutcome.Failed, CheckSaveFailureCodes.AccessDenied), await day.RunAsync(today.AddDays(1)));
        files.ListFault = _ => new UnauthorizedAccessException();
        Assert.Equal(new KarteDailyResult(KarteDailyOutcome.Failed, CheckSaveFailureCodes.AccessDenied), await day.RunAsync(today.AddDays(2)));
        Assert.Equal(2, day.Measured);
    }

    [Fact]
    public async Task Another_process_making_the_record_of_the_day_keeps_this_one_from_it_until_it_ends()
    {
        using var temp = new TempRoot();
        var store = Store(temp.Path);
        var day = new Day(store);
        var today = new DateOnly(2026, 11, 20);
        var ready = Path.Combine(temp.Path, "ready.txt");
        var folder = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(temp.Path.ToUpperInvariant())))[..16];
        var script = $"$s = New-Object System.Threading.Semaphore 1, 1, 'Local\\PCMieru.Karte.Daily.{folder}'; [void]$s.WaitOne(); " +
            $"[System.IO.File]::WriteAllText('{ready}', 'held'); Start-Sleep -Seconds 300";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            start.ArgumentList.Add(argument);
        }

        using var holder = Process.Start(start) ?? throw new InvalidOperationException("The helper process did not start.");
        try
        {
            var deadline = Stopwatch.StartNew();
            while (!File.Exists(ready))
            {
                Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(60), "the helper process never took its turn");
                Assert.False(holder.HasExited, "the helper process ended too early");
                await Task.Delay(50);
            }

            Assert.Equal(KarteDailyOutcome.Elsewhere, (await day.RunAsync(today)).Outcome);
            Assert.Null(day.Remembered);
            Assert.Equal(0, day.Measured);
        }
        finally
        {
            if (!holder.HasExited)
            {
                holder.Kill(entireProcessTree: true);
            }
        }

        Assert.True(holder.WaitForExit(TimeSpan.FromSeconds(30)));
        Assert.Equal(KarteDailyOutcome.Saved, (await day.RunAsync(today)).Outcome);
    }
}

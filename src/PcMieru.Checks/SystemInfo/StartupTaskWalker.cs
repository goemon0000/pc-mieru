using PcMieru.Core;

namespace PcMieru.Checks.SystemInfo;

internal sealed class StartupTaskWalker(IWindowsStartupSource source, StartupScan scan, TimeZoneInfo timeZone, Action check)
{
    private const int FolderLimit = 64;
    private const int TaskLimit = 256;
    private const int DepthLimit = 8;
    private const int TaskHasNotRun = 0x41303; // SCHED_S_TASK_HAS_NOT_RUN
    private const string Source = StartupReader.Tasks;
    private static readonly string[] States = ["unknown", "disabled", "queued", "ready", "running"];
    private static readonly DateTime EmptyComDate = DateTime.FromOADate(0);
    private static readonly DateTime NeverRunComDate = new(1999, 11, 30);
    private int _folders = 1;

    public void Read()
    {
        using var root = source.OpenTasks(check);
        Walk(root, 0);
    }

    private void Walk(IStartupTaskFolder folder, int depth)
    {
        Inspect(() =>
        {
            using var tasks = folder.GetTasks();
            var count = Get(() => tasks.Count);
            if (count == 0)
            {
                return;
            }
            var path = Get(() => folder.Path);
            for (var index = 1; index <= count; index++)
            {
                if (scan.Scanned == TaskLimit)
                {
                    scan.Fail("scanLimit");
                    break;
                }
                scan.Scanned++;
                Inspect(() =>
                {
                    using var task = tasks.Item(index);
                    var name = Get(() => task.Name);
                    var lastResult = Field(() => Value.Ok(task.LastTaskResult, Source));
                    var fields = new StartupFields(
                        State: Field(() => State(task.State)),
                        Enabled: Field(() => Value.Ok(task.Enabled, Source)),
                        LastRunTimeUtc: lastResult.Status == ValueStatus.Ok && lastResult.Data == TaskHasNotRun
                            ? StartupReader.Missing<string>(Source, "neverRun")
                            : Field(() => LastRunTimestamp(task.LastRunTime)),
                        NextRunTimeUtc: Field(() => Timestamp(task.NextRunTime)),
                        LastTaskResult: lastResult);
                    check();
                    scan.Add(path, name, "scheduledTask", fields);
                });
            }
        });

        Inspect(() =>
        {
            using var folders = folder.GetFolders();
            var count = Get(() => folders.Count);
            for (var index = 1; index <= count; index++)
            {
                if (depth == DepthLimit || _folders == FolderLimit)
                {
                    scan.Fail("scanLimit");
                    break;
                }
                _folders++;
                Inspect(() =>
                {
                    using var child = folders.Item(index);
                    Walk(child, depth + 1);
                });
            }
        });
    }

    private void Inspect(Action action)
    {
        check();
        try
        {
            action();
        }
        catch (Exception ex) when (SourceFailure(ex) is { } issue)
        {
            scan.Fail(issue);
        }
    }

    private T Get<T>(Func<T> get)
    {
        check();
        return get();
    }

    private Value<T> Field<T>(Func<Value<T>> read)
    {
        try
        {
            return Get(read);
        }
        catch (Exception ex) when (SourceFailure(ex) is { } issue)
        {
            scan.Fail(issue);
            return StartupReader.Missing<T>(Source, issue);
        }
        catch (Exception ex) when (ex is InvalidCastException or ArgumentException or OverflowException)
        {
            return StartupReader.Missing<T>(Source, "invalidField");
        }
    }

    private static string? SourceFailure(Exception ex) => ex is StartupReadException { Reason: "deadlineExceeded" }
        ? null : StartupReader.Issue(ex);

    private static Value<string> State(int state) => state >= 0 && state < States.Length
        ? Value.Ok(States[state], Source) : StartupReader.Missing<string>(Source, "invalidField");

    private Value<string> LastRunTimestamp(DateTime time) => time.Kind != DateTimeKind.Utc && time == NeverRunComDate
        ? StartupReader.Missing<string>(Source, "neverRun") : Timestamp(time);

    private Value<string> Timestamp(DateTime time)
    {
        if (time == EmptyComDate || time == DateTime.MinValue)
        {
            return StartupReader.Missing<string>(Source, "fieldMissing");
        }
        var local = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
        if (time.Kind != DateTimeKind.Utc && (timeZone.IsInvalidTime(local) || timeZone.IsAmbiguousTime(local)))
        {
            return StartupReader.Missing<string>(Source, "invalidField");
        }
        var utc = time.Kind == DateTimeKind.Utc ? time : TimeZoneInfo.ConvertTimeToUtc(local, timeZone);
        return Value.Ok(TimelineFormat.Utc(utc), Source);
    }
}

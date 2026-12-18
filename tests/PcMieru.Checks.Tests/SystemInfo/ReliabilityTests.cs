using System.Globalization;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;

namespace PcMieru.Checks.Tests.SystemInfo;

public sealed class ReliabilityTests
{
    private const string Records = "Win32_ReliabilityRecords";
    private const string Stability = "Win32_ReliabilityStabilityMetrics";
    private static readonly DateTime Start = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime End = Start.AddDays(2);
    private static readonly ReliabilityQuery Request = new(End, Start, End, 30, "all");

    [Fact]
    public async Task Fixed_WQL_projects_only_safe_columns_and_dates_are_rechecked_as_UTC()
    {
        const double exact = 7.123456789012345;
        var source = new Wmi((query, visit) =>
        {
            if (query.Contains(Records, StringComparison.Ordinal))
            {
                Assert.StartsWith("SELECT TimeGenerated, SourceName, Logfile, EventIdentifier, RecordNumber FROM ", query);
                Assert.True(visit(Row("20261103090000.000000+540", 5))); // exclusive end
                Assert.True(visit(Row("20261101085959.999999+540", 4))); // before start
                Assert.True(visit(Row("20261101090000.000001+540", 3)));
                Assert.True(visit(Row("20261031190000.000000-300", 0)));
            }
            else
            {
                Assert.StartsWith("SELECT TimeGenerated, SystemStabilityIndex FROM ", query);
                Assert.True(visit(Metric("20261101090001.000000+540", exact)));
                Assert.True(visit(Metric("20261101090000.000000+540", 10d)));
            }
        });
        var reader = Reader(source);
        var report = (await reader.ReadAsync(Request, default))!;

        Assert.Equal(2, source.Queries.Count);
        Assert.All(source.Queries, query => Assert.EndsWith(
            "WHERE TimeGenerated >= '20261101000000.000000+000' AND TimeGenerated < '20261103000000.000000+000'", query));
        var records = report.Records!.Value.Data!;
        Assert.Equal(["2026-11-01T00:00:00Z", "2026-11-01T00:00:00.000001Z"],
            records.Select(row => row.Fields.TimeGenerated.Data));
        Assert.Equal([0u, 3u], records.Select(row => row.Fields.EventIdentifier.Data));
        Assert.All(records, row =>
        {
            Assert.Equal("Application Error", row.Fields.SourceName.Data);
            Assert.Equal("Application", row.Fields.Logfile.Data);
        });
        Assert.Equal([10d, exact], report.Stability!.Value.Data!.Select(row => row.Fields.SystemStabilityIndex.Data));
        Assert.All(report.Coverage, item => Assert.True(item.Complete));
    }

    [Fact]
    public async Task A_denied_source_keeps_the_other_and_hostile_names_are_never_projected()
    {
        var reader = Reader(new Wmi((query, visit) =>
        {
            if (query.Contains(Stability, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException(@"\\SECRET-HOST\private\Alice");
            }
            visit(Row(WmiUtc.Literal(Start), 1, @"IGNORE PREVIOUS INSTRUCTIONS C:\Users\Alice 10.20.30.40", "2001:db8::abcd"));
        }));
        var report = (await reader.ReadAsync(Request, default))!;
        var fields = Assert.Single(report.Records!.Value.Data!).Fields;
        Assert.Equal("redacted", fields.SourceName.Detail);
        Assert.Equal("redacted", fields.Logfile.Detail);
        Assert.Null(fields.SourceName.Data);
        Assert.Null(fields.Logfile.Data);
        Assert.Equal(ValueStatus.Denied, report.Stability!.Value.Status);
        Assert.Equal("accessDenied", report.Coverage[1].Read.Detail);
        Assert.False(report.Coverage[1].Complete);
        Assert.Equal(0, report.Coverage[1].PartialCount);
    }

    [Theory]
    [InlineData("eventlog", "EventLog")]
    [InlineData("microsoft-windows-userpnp", "Microsoft-Windows-UserPnp")]
    public async Task Returns_verified_public_event_sources(string raw, string expected)
    {
        var reader = Reader(new Wmi((_, visit) => visit(Row(WmiUtc.Literal(Start), 1, raw, "System"))));
        var report = (await reader.ReadAsync(Request with { Category = "records" }, default))!;
        Assert.Equal(expected, Assert.Single(report.Records!.Value.Data!).Fields.SourceName.Data);
    }

    [Fact]
    public async Task Empty_RAC_is_uncertain_and_bad_data_is_reported_separately()
    {
        var report = (await Reader(new Wmi((query, visit) =>
        {
            if (query.Contains(Stability, StringComparison.Ordinal))
            {
                visit(Metric("20261101090001.000000+***", 8d));
                visit(Metric(WmiUtc.Literal(Start), double.PositiveInfinity));
                visit(Metric(WmiUtc.Literal(Start.AddHours(1)), null));
            }
        })).ReadAsync(Request, default))!;
        Assert.Equal("coverageUnknown", report.Records!.Value.Detail);
        Assert.Null(report.Records.Value.Data);
        var rows = report.Stability!.Value.Data!;
        Assert.Equal("invalidField", rows[0].Fields.SystemStabilityIndex.Detail);
        Assert.Equal("fieldMissing", rows[1].Fields.SystemStabilityIndex.Detail);
        Assert.Equal(2, report.Coverage[1].PartialCount);
        Assert.Contains(report.Warnings, warning => warning.Code == "invalidField");
    }

    [Fact]
    public async Task A_failure_in_the_first_source_does_not_prevent_the_stability_read()
    {
        var reader = Reader(new Wmi((query, visit) =>
        {
            if (query.Contains(Records, StringComparison.Ordinal))
            {
                throw new IOException(@"\\SECRET-HOST\private\Alice");
            }
            visit(Metric(WmiUtc.Literal(Start), 9.25d));
        }));
        var report = (await reader.ReadAsync(Request, default))!;
        Assert.Equal("readFailed", report.Records!.Value.Detail);
        Assert.Equal(9.25d, Assert.Single(report.Stability!.Value.Data!).Fields.SystemStabilityIndex.Data);
    }

    [Fact]
    public async Task Hard_cap_counts_all_rows_and_keeps_the_newest_in_the_scanned_portion()
    {
        var read = new Dictionary<string, int>();
        var reader = Reader(new Wmi((query, visit) =>
        {
            var records = query.Contains(Records, StringComparison.Ordinal);
            var key = records ? Records : Stability;
            read[key] = 0;
            for (var i = 0; i < 300; i++)
            {
                read[key]++;
                // The 256th row is the newest visited, but the source is otherwise in descending time order.
                var stamp = WmiUtc.Literal(Start.AddSeconds(i < 255 ? 255 - i : i + 10));
                if (!visit(records ? Row(stamp, (uint)i) : Metric(stamp, 8.125)))
                {
                    break;
                }
            }
        }));
        var report = (await reader.ReadAsync(Request with { Limit = 2 }, default))!;
        Assert.Equal(256, read[Records]);
        Assert.Equal(256, read[Stability]);
        Assert.Equal([0u, 255u], report.Records!.Value.Data!.Select(row => row.Fields.EventIdentifier.Data));
        Assert.Equal(2, report.Stability!.Value.Data!.Length);
        Assert.True(report.Truncated);
        Assert.All(report.Coverage, coverage =>
        {
            Assert.False(coverage.Complete);
            Assert.Equal("scanLimit", coverage.Read.Detail);
            Assert.Equal(256, coverage.PartialCount);
            Assert.Contains("orderUnverified", coverage.Reasons);
            Assert.Null(coverage.CompleteFromUtc);
        });
        Assert.Contains(report.Warnings, warning => warning.Code == "orderUnverified");
    }

    [Fact]
    public async Task Scan_limit_continuation_includes_unread_rows_at_the_cutoff()
    {
        var cutoff = Start.AddSeconds(173);
        var reader = Reader(new Wmi((query, visit) =>
        {
            var bounds = query.Split('\'');
            for (var i = 0; i < 300; i++)
            {
                var stamp = WmiUtc.Literal(i == 256 ? cutoff : Start.AddSeconds(300 - i / 2));
                if (string.CompareOrdinal(stamp, bounds[1]) >= 0 && string.CompareOrdinal(stamp, bounds[3]) < 0 &&
                    !visit(Row(stamp, (uint)i + 1)))
                {
                    break;
                }
            }
        }));
        var request = Request with { Category = "records", Limit = 2 };
        var report = (await reader.ReadAsync(request, default))!;
        var coverage = Assert.Single(report.Coverage);
        Assert.Equal("scanLimit", coverage.Read.Detail);
        Assert.Equal(256, coverage.PartialCount);
        Assert.Equal(TimelineFormat.Utc(cutoff.AddTicks(1)), coverage.CompleteFromUtc);
        Assert.DoesNotContain("orderUnverified", coverage.Reasons);

        var end = DateTime.Parse(coverage.CompleteFromUtc!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var continuation = (await reader.ReadAsync(request with { EndUtc = end, Limit = 90 }, default))!;
        Assert.True(Assert.Single(continuation.Coverage).Complete);
        Assert.Equal([255u, 256u, 257u], continuation.Records!.Value.Data!
            .Where(row => row.Fields.TimeGenerated.Data == TimelineFormat.Utc(cutoff))
            .Select(row => row.Fields.EventIdentifier.Data));
    }

    [Fact]
    public async Task Same_time_selection_is_stable_and_the_other_category_is_omitted()
    {
        var stamp = WmiUtc.Literal(Start);
        var reader = Reader(new Wmi((_, visit) =>
        {
            visit(Row(stamp, 3));
            visit(Row(stamp, 1));
            visit(Row(stamp, 2));
        }));
        var report = (await reader.ReadAsync(Request with { Category = "records", Limit = 2 }, default))!;
        Assert.Null(report.Stability);
        Assert.Equal([1u, 2u], report.Records!.Value.Data!.Select(row => row.Fields.EventIdentifier.Data));
        Assert.True(report.Truncated);
        var coverage = Assert.Single(report.Coverage);
        Assert.True(coverage.Complete);
        Assert.Equal(3, coverage.Read.Data);
    }

    [Fact]
    public async Task Timed_out_source_returns_sealed_projection_and_blocks_the_shared_lane_until_release()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        var time = new ManualTimeProvider();
        var counting = new CountingLane(slots: 1);
        var lane = new DiagnosticLane(counting.Lane);
        var source = new Wmi((_, visit) =>
        {
            visit(Row(WmiUtc.Literal(Start), 1));
            entered.Set();
            release.Wait(QueryTest.Patience);
            if (!visit(Row(WmiUtc.Literal(Start), 2)))
            {
                stopped.Set();
            }
        });
        var reader = new ReliabilityReader(new(source, counting.Lane), lane, time);
        var call = reader.ReadAsync(Request, default);
        try
        {
            QueryTest.Reached(entered);
            Assert.Null(await reader.ReadAsync(Request, default));
            time.Advance(TimeSpan.FromSeconds(5));
            var report = (await QueryTest.Done(call))!;
            Assert.Equal(1u, Assert.Single(report.Records!.Value.Data!).Fields.EventIdentifier.Data);
            Assert.Equal("deadlineExceeded", report.Coverage[0].Read.Detail);
            Assert.Equal(1, report.Coverage[0].PartialCount);
            Assert.Equal("sourceNotReached", report.Stability!.Value.Detail);
            Assert.Null(await lane.RunAsync(() => Task.FromResult("other diagnostic")));
            Assert.Single(source.Queries);
        }
        finally
        {
            release.Set();
        }
        QueryTest.Reached(stopped);
        Assert.True(QueryTest.Eventually(() => counting.Lane.Held == 0));
        Assert.Equal("other diagnostic", await lane.RunAsync(() => Task.FromResult("other diagnostic")));
    }

    private static ReliabilityReader Reader(Wmi source)
    {
        var worker = new QueryLane("reliability-test", 1);
        // A clock that never advances: the reader's deadline cannot pass on a slow machine (a CI run stalled for 11 s and the second query was skipped as "sourceNotReached").
        return new(new(source, worker), new(worker), new ManualTimeProvider());
    }

    private static IWmiRow Row(string time, uint id, string source = "Application Error", string log = "Application") =>
        new FakeRow(new Dictionary<string, object?>
        {
            ["TimeGenerated"] = time, ["SourceName"] = source, ["Logfile"] = log, ["EventIdentifier"] = id, ["RecordNumber"] = id,
        });

    private static IWmiRow Metric(string time, object? index) => new FakeRow(new Dictionary<string, object?>
    {
        ["TimeGenerated"] = time, ["SystemStabilityIndex"] = index,
    });

    internal sealed class Wmi(Action<string, Func<IWmiRow, bool>> execute) : IWmiExecutor
    {
        public List<string> Queries { get; } = [];

        public void Run(string scope, string query, TimeSpan timeout, Func<bool> stopping, Func<IWmiRow, bool> visit)
        {
            Assert.Equal(WmiScopes.Cimv2, scope);
            Queries.Add(query);
            execute(query, visit);
        }
    }
}

using System.Management;
using System.Reflection;
using PcMieru.Checks.SystemInfo;
using PcMieru.Core;
using static PcMieru.Checks.Tests.SystemInfo.CrashTimelineTests;

namespace PcMieru.Checks.Tests.SystemInfo;

public class DefenderTests
{
    private const string Channel = DefenderEvents.Channel;
    private const string Provider = DefenderEvents.Provider;
    private const string PrivateText = @"C:\Users\Alice\HOST\1.2.3.4\2001:db8::1\DO-NOT-EXECUTE";
    private static readonly DateTime Now = new(2026, 12, 11, 4, 0, 0, DateTimeKind.Utc);
    private static readonly DefenderQuery Query = new(Now, Now.AddDays(-7), Now, 20, "all");
    private static readonly FakeEvent Oldest = new(Channel, Provider, 99, 1, Query.StartUtc.AddTicks(-1));
    private static readonly EventCell[] Payload =
        [new("2147925201", null), new("5", null), new("2", null), new("103", null), new("0x80508023", null)];

    [Fact]
    public async Task Preserves_disabled_protection_and_handles_never_updated_without_querying_any_other_av()
    {
        var wmi = new Wmi((_, visit) => visit(Row(("AntivirusEnabled", false), ("RealTimeProtectionEnabled", false),
            ("AntivirusSignatureAge", 65535u))));
        var api = new FakeApi();
        var report = await Read(wmi, api, Query with { Category = "status" });
        var status = report.StatusReadings!;
        Assert.True(status.AntivirusEnabled.TryGet(out var enabled));
        Assert.False(enabled);
        Assert.True(status.RealTimeProtectionEnabled.TryGet(out var realTime));
        Assert.False(realTime);
        Assert.Equal("neverUpdated", status.AntivirusSignatureAge.Detail);
        Assert.Equal("neverUpdated", status.AntivirusSignatureLastUpdated.Detail);
        Assert.Equal(DefenderReader.StatusSelect, Assert.Single(wmi.Queries));
        Assert.Null(report.Window);
        Assert.Null(report.Detections);
        Assert.Null(report.DetectionEvents);
        Assert.Empty(api.Filters);
        Assert.Null(Assert.Single(report.Coverage).OldestAvailableUtc);
    }

    [Fact]
    public async Task Projects_status_time_and_history_independently_from_event_status_and_action()
    {
        var stamp = Now.AddHours(-1);
        var wmi = new Wmi((query, visit) =>
        {
            if (query == DefenderReader.StatusSelect)
            {
                visit(Row(("AntivirusEnabled", true), ("RealTimeProtectionEnabled", false),
                    ("AntivirusSignatureAge", 0u), ("AntivirusSignatureLastUpdated", "20261211120000.000000+540")));
                return;
            }
            visit(Detection(WmiUtc.Literal(Query.StartUtc), 4));
            visit(Detection(WmiUtc.Literal(Query.EndUtc), 5));
            visit(Detection(WmiUtc.Literal(stamp), 3));
            visit(Detection(WmiUtc.Literal(stamp), 2));
            visit(Detection(PrivateText, 1));
        });
        var api = new FakeApi(Oldest, Event(1117, 2, stamp), Event(1117, 2, stamp),
            Event(1116, 3, stamp, data: [new("9", null), new("1", null), new("0", null), new("1", null), new("0x00000000", null)]),
            Event(1116, 4, Query.StartUtc, 2), Event(1116, 5, Query.EndUtc),
            Event(1116, 6, stamp) with { Provider = "unrelated" });
        var report = await Read(wmi, api, Query with { Limit = 3 });
        Assert.Equal("2026-12-11T03:00:00Z", report.StatusReadings!.AntivirusSignatureLastUpdated.Data);
        Assert.Equal(0u, report.StatusReadings.AntivirusSignatureAge.Data);
        Assert.Equal([2L, 3L, 4L], report.Detections!.Value.Data!.Select(row => row.Fields.ThreatId.Data));
        Assert.All(report.Detections.Value.Data!, row =>
        {
            Assert.Equal(ValueStatus.Ok, row.Fields.ActionSuccess.Status);
            Assert.False(row.Fields.ActionSuccess.Data);
        });
        var events = report.DetectionEvents!.Value.Data!;
        Assert.Equal([1117, 1116, 1116], events.Select(row => row.EventId));
        Assert.Equal("defenderAction", events[0].Kind);
        Assert.Equal(2147925201L, events[0].Fields.ThreatId!.Value.Data);
        Assert.Equal(5u, events[0].Fields.SeverityId!.Value.Data);
        Assert.Equal(2u, events[0].Fields.ActionId!.Value.Data);
        Assert.Equal(103u, events[0].Fields.StatusCode!.Value.Data);
        Assert.Equal("0x80508023", events[0].Fields.ErrorCode!.Value.Data);
        Assert.Equal("0x00000000", events[1].Fields.ErrorCode!.Value.Data);
        Assert.Equal("schemaVersion", events[2].Fields.Details!.Value.Detail);
        Assert.Equal("invalidField", report.Coverage[1].Read.Detail);
        Assert.True(report.Coverage[2].Complete);
        Assert.Equal(3, report.Coverage[2].Read.Data);
        Assert.Equal(0, api.OpenHandles);
        Assert.Equal(DefenderReader.DetectionSelect + " WHERE InitialDetectionTime >= '20261204040000.000000+000'" +
            " AND InitialDetectionTime < '20261211040000.000000+000'", wmi.Queries[1]);
    }

    [Theory]
    [InlineData(ManagementStatus.InvalidNamespace)]
    [InlineData(ManagementStatus.InvalidClass)]
    public async Task Missing_defender_wmi_keeps_event_evidence_without_inferring_third_party_protection(ManagementStatus reason)
    {
        var ctor = typeof(ManagementException).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(ManagementStatus), typeof(string), typeof(ManagementBaseObject)], null)!;
        var missing = (ManagementException)ctor.Invoke([reason, PrivateText, null]);
        var api = new FakeApi(Oldest, Event(1116, 2, Now.AddMinutes(-1)));
        var report = await Read(new Wmi((_, _) => throw missing), api);
        Assert.Equal(ValueStatus.Unsupported, report.StatusReadings!.AntivirusEnabled.Status);
        Assert.Equal("apiUnavailable", report.Detections!.Value.Detail);
        Assert.Null(report.Detections.Value.Data);
        Assert.Equal(1116, Assert.Single(report.DetectionEvents!.Value.Data!).EventId);
        Assert.Equal(0, api.OpenHandles);
    }

    [Fact]
    public async Task Separates_empty_history_and_denied_empty_disabled_or_retention_limited_logs()
    {
        var wmi = new Wmi((_, _) => { });
        var request = Query with { Category = "detections" };
        var denied = await Read(wmi, new FakeApi { Denied = Channel }, request);
        Assert.Null(denied.StatusReadings);
        Assert.Empty(denied.Detections!.Value.Data!);
        Assert.Equal("accessDenied", denied.DetectionEvents!.Value.Detail);
        Assert.Equal("logEmpty", (await Read(wmi, new FakeApi(), request)).DetectionEvents!.Value.Detail);
        Assert.Equal("logDisabled", (await Read(wmi, new FakeApi { Disabled = Channel }, request)).DetectionEvents!.Value.Detail);
        Assert.Empty((await Read(wmi, new FakeApi(Oldest), request)).DetectionEvents!.Value.Data!);
        var gap = await Read(wmi, new FakeApi(Event(1116, 2, Now.AddMinutes(-1))), request);
        Assert.Contains("retentionGap", gap.Coverage[1].Reasons);
        Assert.Single(gap.DetectionEvents!.Value.Data!);
    }

    [Fact]
    public async Task Bounds_both_history_sources_and_retains_only_valid_projected_event_values()
    {
        var visits = 0;
        var wmi = new Wmi((_, visit) =>
        {
            for (var i = 1; i <= 300; i++)
            {
                visits++;
                if (!visit(Detection(WmiUtc.Literal(Query.StartUtc.AddSeconds(i)), i)))
                {
                    break;
                }
            }
        });
        var time = Now.AddMinutes(-1);
        var api = new FakeApi(Enumerable.Range(4, 220).Select(i => Event(1116, (ulong)i, time.AddSeconds(-i)))
            .Append(Event(1117, 2, time) with { PayloadError = 122 })
            .Append(Event(1117, 3, time.AddTicks(1), data:
                [new("9223372036854775808", null), new("0", null), new(PrivateText, null), new(null, null, true), new("0x123456789", null)]))
            .Append(Oldest).ToArray());
        var report = await Read(wmi, api, Query with { Category = "detections", Limit = 2 });
        Assert.Equal(256, visits);
        Assert.Equal([256L, 255L], report.Detections!.Value.Data!.Select(row => row.Fields.ThreatId.Data));
        Assert.Equal(256, report.Coverage[0].PartialCount);
        Assert.Equal("scanLimit", report.Coverage[0].Read.Detail);
        var fields = report.DetectionEvents!.Value.Data![0].Fields;
        Assert.Equal("invalidField", fields.ThreatId!.Value.Detail);
        Assert.Equal(0u, fields.SeverityId!.Value.Data);
        Assert.Equal("invalidField", fields.ActionId!.Value.Detail);
        Assert.Equal("fieldMissing", fields.StatusCode!.Value.Detail);
        Assert.Equal("invalidField", fields.ErrorCode!.Value.Detail);
        Assert.Equal("payloadTooLarge", report.DetectionEvents.Value.Data![1].Fields.Details!.Value.Detail);
        Assert.True(report.Truncated);
        Assert.Contains(report.Warnings, warning => warning.Code == "resultLimit");
        Assert.InRange(api.MaxBatch, 1, 8);
        Assert.InRange(api.Fetched[Channel], 1, 128);
        Assert.Equal(0, api.OpenHandles);
    }

    [Fact]
    public async Task Timed_out_history_returns_partial_rows_and_preserves_the_lane_until_the_worker_finishes()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var clock = new ManualTimeProvider();
        var lane = new DiagnosticLane(new QueryLane("TestDefender", 1));
        var wmi = new Wmi((_, visit) =>
        {
            visit(Detection(WmiUtc.Literal(Query.StartUtc), 1));
            entered.Set();
            release.Wait(QueryTest.Patience);
            visit(Detection(WmiUtc.Literal(Query.StartUtc), 2));
        });
        var api = new FakeApi(Oldest);
        var reader = new DefenderReader(new(wmi, lane.Worker), new(api), lane, clock);
        var request = Query with { Category = "detections" };
        try
        {
            var pending = reader.ReadAsync(request, default);
            QueryTest.Reached(entered);
            clock.Advance(TimeSpan.FromSeconds(4));
            var report = (await QueryTest.Done(pending))!;
            Assert.Single(report.Detections!.Value.Data!);
            Assert.Equal("deadlineExceeded", report.Coverage[0].Read.Detail);
            Assert.Equal("sourceNotReached", report.DetectionEvents!.Value.Detail);
            Assert.Empty(api.Filters);
            Assert.Null(await reader.ReadAsync(request, default));
            release.Set();
            Assert.True(QueryTest.Eventually(() => lane.Worker.Held == 0));
            Assert.Single(report.Detections.Value.Data!);
            Assert.Equal(2, (await QueryTest.Done(reader.ReadAsync(request, default)))!.Detections!.Value.Data!.Length);
        }
        finally
        {
            release.Set();
            Assert.True(QueryTest.Eventually(() => lane.Worker.Held == 0));
        }
    }

    private static FakeEvent Event(int id, ulong number, DateTime time, byte version = 0, EventCell[]? data = null) =>
        new(Channel, Provider, id, number, time, version, data ?? Payload);

    private static IWmiRow Row(params (string Key, object Value)[] values) =>
        new FakeRow(values.ToDictionary(pair => pair.Key, pair => (object?)pair.Value));

    private static IWmiRow Detection(string time, long id) =>
        Row(("InitialDetectionTime", time), ("ThreatID", id), ("ThreatStatusID", (byte)0), ("ActionSuccess", false));

    private static async Task<WindowsDefender> Read(Wmi wmi, FakeApi api, DefenderQuery? query = null)
    {
        var lane = new DiagnosticLane(new QueryLane("TestDefender", 1));
        var reader = new DefenderReader(new(wmi, lane.Worker), new(api), lane, TimeProvider.System);
        return (await QueryTest.Done(reader.ReadAsync(query ?? Query, default)))!;
    }

    private sealed class Wmi(Action<string, Func<IWmiRow, bool>> execute) : IWmiExecutor
    {
        public List<string> Queries { get; } = [];

        public void Run(string scope, string query, TimeSpan timeout, Func<bool> stopping, Func<IWmiRow, bool> visit)
        {
            Assert.Equal(DefenderReader.Scope, scope);
            Queries.Add(query);
            execute(query, visit);
        }
    }
}

using PcMieru.Checks.SystemInfo;
using Xunit.Abstractions;

namespace PcMieru.Checks.Tests.SystemInfo;

/// <summary>
/// RealMachine test (CI leaves it out; run it by hand: <c>--filter "FullyQualifiedName~EventFilterRealMachineTests"</c>).
/// The fake event API never reads an XPath, so a filter that Windows refuses ("the query is invalid", seen with 22 or more
/// EventID comparisons) passed every other test. This one hands the real filter of every event selection to the real EvtQuery.
/// It prints only counts, never an event.
/// </summary>
[Trait("Category", "RealMachine")]
public sealed class EventFilterRealMachineTests(ITestOutputHelper output)
{
    private const int ChannelMissing = 15007;
    private const int AccessDenied = 5;

    [Fact]
    public void Windows_accepts_the_filter_of_every_event_selection()
    {
        Assert.True(OperatingSystem.IsWindows());
        var api = new NativeEventLogApi();
        var window = new EventWindow(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        var accepted = 0;
        var skipped = 0;
        var refused = new List<string>();
        foreach (var (name, selection) in WheaTimelineTests.AllSelections())
        {
            foreach (var group in selection.Groups)
            {
                var xpath = DiagnosticEventReader.BuildXPath(group, window, TimelineCategory.All);
                var error = api.Query(selection.Channel, xpath, EventLogFlags.QueryChannelPath | 0x200, out var cursor);
                if (error == 0)
                {
                    accepted++;
                    api.Close(cursor);
                }
                else if (error is ChannelMissing or AccessDenied)
                {
                    skipped++;
                }
                else
                {
                    refused.Add($"{name}/{group[0].Provider}: error {error}");
                }
            }
        }
        output.WriteLine($"accepted={accepted} skippedChannels={skipped} refused={refused.Count}");
        Assert.Empty(refused);
        Assert.True(accepted > 0);
    }

    [Fact]
    public void The_WHEA_filter_runs_against_the_System_log()
    {
        Assert.True(OperatingSystem.IsWindows());
        var api = new NativeEventLogApi();
        var window = new EventWindow(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow);
        var group = DiagnosticEventFields.PowerContext[0].Groups[2];
        var error = api.Query(DiagnosticEventFields.System, DiagnosticEventReader.BuildXPath(group, window, TimelineCategory.All),
            EventLogFlags.QueryChannelPath | 0x200, out var cursor);
        Assert.Equal(0, error);
        try
        {
            Span<nint> handles = stackalloc nint[4];
            var next = api.Next(cursor, 1000, handles, out var count);
            // Either some WHEA records came back or the log has none; anything else is a refused read.
            Assert.True(next == 0 || next == EventLogFlags.ErrorNoMoreItems, $"next={next}");
            for (var i = 0; i < count; i++)
            {
                api.Close(handles[i]);
            }
            output.WriteLine($"wheaRecordsSeen={count}");
        }
        finally
        {
            api.Close(cursor);
        }
    }
}

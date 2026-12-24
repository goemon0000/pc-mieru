using System.IO.Pipes;
using System.Security.Principal;
using PcMieru.NetMeter;

namespace PcMieru.Core.Tests.NetMeter;

/// <summary>
/// Two small native units of the meter, tested in this process without administrator rights: the pipe wait of the server, and what the ETW
/// session does with its native memory when its processing thread has not ended. Nothing here opens an ETW session.
/// </summary>
public sealed class MeterNativeUnitTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private const long TicksPerSecond = 10_000_000;

    private static PipeServer NewServer(string name, SafeKernelHandle parent, SafeKernelHandle stop)
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var server = PipeServer.Create(name, sid, parent, stop, () => { }, out var error);
        Assert.True(server is not null, "the pipe was not created: " + error);
        return server;
    }

    [Fact]
    public async Task A_client_that_connected_and_closed_before_the_wait_does_not_end_the_wait()
    {
        var name = "pcm-test-" + Guid.NewGuid().ToString("N");
        using var parent = Native.CreateEventW(0, true, false, 0);
        using var stop = Native.CreateEventW(0, true, false, 0);
        using var server = NewServer(name, parent, stop);

        // The client takes its place in the (still listening) pipe and goes away again before the server has called ConnectNamedPipe: that call answers ERROR_NO_DATA.
        using (var first = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None))
        {
            first.Connect((int)Patience.TotalMilliseconds);
        }

        var deadline = MeterClock.Now() + (30 * TicksPerSecond);
        var waiting = Task.Run(() => server.Connect(deadline));

        // The wait is still going on (it did not end as Broken); the next client is the one it serves.
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted, "the wait ended before the second client came");
        using var second = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
        second.Connect((int)Patience.TotalMilliseconds);
        Assert.Equal(PipeOutcome.Done, await waiting.WaitAsync(Patience));
    }

    [Fact]
    public async Task The_wait_after_a_client_that_came_and_went_still_ends_at_its_deadline()
    {
        var name = "pcm-test-" + Guid.NewGuid().ToString("N");
        using var parent = Native.CreateEventW(0, true, false, 0);
        using var stop = Native.CreateEventW(0, true, false, 0);
        using var server = NewServer(name, parent, stop);
        using (var first = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None))
        {
            first.Connect((int)Patience.TotalMilliseconds);
        }

        var deadline = MeterClock.Now() + (1 * TicksPerSecond);
        Assert.Equal(PipeOutcome.TimedOut, await Task.Run(() => server.Connect(deadline)).WaitAsync(Patience));
    }

    [Fact]
    public async Task The_wait_goes_through_the_pause_after_a_client_that_came_and_went_and_hears_a_stop_in_it()
    {
        // The other tests of the pause call PauseBeforeRetry by hand, and a stop that is already set is also heard by the NEXT wait (Finish), so neither shows that Connect uses the pause (a plain Sleep(1) in its place would
        // pass them). This counts: one client that came and went makes ERROR_NO_DATA once, so the wait goes through the pause once, and with the stop already set the pause is where it is heard.
        var name = "pcm-test-" + Guid.NewGuid().ToString("N");
        using var parent = Native.CreateEventW(0, true, false, 0);
        using var stop = Native.CreateEventW(0, true, false, 0);
        using var server = NewServer(name, parent, stop);
        using (var first = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None))
        {
            first.Connect((int)Patience.TotalMilliseconds);
        }

        Assert.Equal(0, server.RetryPauses);
        Assert.True(Native.SetEvent(stop));
        Assert.Equal(PipeOutcome.StopRequested, await Task.Run(() => server.Connect(deadline: 0)).WaitAsync(Patience));
        Assert.Equal(1, server.RetryPauses);
    }

    [Fact]
    public async Task The_pause_between_tries_after_a_client_that_came_and_went_is_ended_by_the_parent_exiting_or_a_stop_and_is_short_otherwise()
    {
        var name = "pcm-test-" + Guid.NewGuid().ToString("N");
        using var parent = Native.CreateEventW(0, true, false, 0);
        using var stop = Native.CreateEventW(0, true, false, 0);
        using var server = NewServer(name, parent, stop);

        // Nothing has happened: the pause ends by itself (its own 1 ms) with "go on". That it is short is not timed here: a test that waits on the clock is the kind the repo guard keeps out, and a pause that did not end turns this red through WaitAsync(Patience) instead of hanging.
        Assert.Null(await Task.Run(() => server.PauseBeforeRetry()).WaitAsync(Patience));

        Assert.True(Native.SetEvent(stop));
        Assert.Equal(PipeOutcome.StopRequested, server.PauseBeforeRetry());

        // Both: the parent is named first, as everywhere else in the server.
        Assert.True(Native.SetEvent(parent));
        Assert.Equal(PipeOutcome.ParentGone, server.PauseBeforeRetry());
    }

    [Fact]
    public async Task A_stop_and_an_exiting_parent_are_heard_while_clients_keep_connecting_and_closing()
    {
        var name = "pcm-test-" + Guid.NewGuid().ToString("N");
        using var parent = Native.CreateEventW(0, true, false, 0);
        using var stop = Native.CreateEventW(0, true, false, 0);
        using var server = NewServer(name, parent, stop);
        using var quiet = new CancellationTokenSource();
        var hammer = Task.Run(() =>
        {
            while (!quiet.IsCancellationRequested)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
                    client.Connect(200);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
                {
                    // the server is between two clients
                }
            }
        });
        try
        {
            Assert.True(Native.SetEvent(stop));

            // A client that is still connected when the wait starts is a client like any other (it is served: Done); otherwise the stop is heard, and always within a short time.
            var outcome = await Task.Run(() =>
            {
                PipeOutcome last;
                while ((last = server.Connect(deadline: 0)) == PipeOutcome.Done)
                {
                    server.Disconnect();
                }

                return last;
            }).WaitAsync(Patience);
            Assert.Equal(PipeOutcome.StopRequested, outcome);
        }
        finally
        {
            quiet.Cancel();
            await hammer.WaitAsync(Patience);
        }
    }

    [Fact]
    public void Stop_does_not_free_the_native_blocks_while_the_processing_thread_is_still_running()
    {
        using var release = new ManualResetEventSlim();
        var consumer = new Thread(() => release.Wait(Patience)) { IsBackground = true };
        consumer.Start();
        var session = new EtwSession { ConsumerJoinMs = 100 };
        session.AdoptForTest(consumer);

        session.Stop();
        Assert.True(session.BlocksAllocated, "the blocks were freed under a thread that is still running");

        release.Set();
        Assert.True(consumer.Join(Patience));
        session.Stop();
        Assert.False(session.BlocksAllocated, "the blocks stayed allocated after the thread ended");
    }

    [Fact]
    public void Stop_frees_the_native_blocks_at_once_when_the_processing_thread_has_ended()
    {
        var consumer = new Thread(() => { }) { IsBackground = true };
        consumer.Start();
        Assert.True(consumer.Join(Patience));
        var session = new EtwSession { ConsumerJoinMs = 100 };
        session.AdoptForTest(consumer);

        session.Stop();
        Assert.False(session.BlocksAllocated);
        session.Stop(); // safe to repeat
    }
}

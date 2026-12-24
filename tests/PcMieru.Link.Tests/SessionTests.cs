using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace PcMieru.Link.Tests;

public sealed class SessionTests
{
    private const string Name = "pcm-screen-20261224-101500.png";

    private static async Task Until(Func<bool> condition)
    {
        var end = Environment.TickCount64 + 10_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < end, "the expected event did not come");
            await Task.Delay(20);
        }
    }

    private static Answer Listed(long id, params JsonObject[] entries) =>
        FakeDevice.Ok(id, new JsonObject { ["files"] = new JsonArray([.. entries.Cast<JsonNode>()]) });

    [Theory]
    [InlineData("../pcm-screen-20261224-101500.png")]
    [InlineData("..\\pcm-screen-20261224-101500.png")]
    [InlineData("C:\\pcm-screen-20261224-101500.png")]
    [InlineData("/pcm-screen-20261224-101500.png")]
    [InlineData("pcm-screen-20261224-101500.PNG")]
    [InlineData("pcm-screen-20261224-101500.exe")]
    [InlineData("pcm-screen-20261224-101500.png.exe")]
    [InlineData("pcm-screen-20261224-101500.png\n")]
    [InlineData("pcm-screen-2026-101500.png")]
    [InlineData("pcm-SCREEN-20261224-101500.png")]
    [InlineData("pcm-screen-２０２６１２２４-101500.png")]
    [InlineData("pcm-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa-20261224-101500.png")]
    public async Task A_file_name_of_another_shape_is_refused(string name)
    {
        using var device = new FakeDevice { On = (op, _, id) => op == "results" ? Listed(id, FakeDevice.Entry(name, 1, new string('a', 64))) : null };
        await using var pc = await device.ConnectAsync();
        Assert.Equal(LinkError.Protocol, (await Assert.ThrowsAsync<LinkException>(() => pc.ResultsAsync())).Error);
    }

    [Theory]
    [InlineData(201, 1)]
    [InlineData(1, (8 * 1024 * 1024) + 1)]
    [InlineData(1, -1)]
    [InlineData(33, 8 * 1024 * 1024)]
    public async Task Too_many_or_too_large_files_are_refused(int count, int bytes)
    {
        using var device = new FakeDevice
        {
            On = (op, _, id) => op == "results"
                ? Listed(id, [.. Enumerable.Range(0, count).Select(i => FakeDevice.Entry($"pcm-screen-20261224-{i:D6}.png", bytes, new string('a', 64)))])
                : null,
        };
        await using var pc = await device.ConnectAsync();
        Assert.Equal(LinkError.Protocol, (await Assert.ThrowsAsync<LinkException>(() => pc.ResultsAsync())).Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_same_name_twice_or_a_hash_of_another_shape_is_refused(bool twice)
    {
        var entry = FakeDevice.Entry(Name, 1, new string('a', twice ? 64 : 63));
        using var device = new FakeDevice
        {
            On = (op, _, id) => op != "results" ? null : twice ? Listed(id, entry, (JsonObject)entry.DeepClone()) : Listed(id, entry),
        };
        await using var pc = await device.ConnectAsync();
        Assert.Equal(LinkError.Protocol, (await Assert.ThrowsAsync<LinkException>(() => pc.ResultsAsync())).Error);
    }

    [Fact]
    public async Task A_file_arrives_as_results_announced_it()
    {
        using var device = new FakeDevice();
        device.Files.Add((Name, Samples.Png()));
        await using var pc = await device.ConnectAsync();
        var file = Assert.Single(await pc.ResultsAsync());
        Assert.Equal(Samples.Png(), await pc.FileAsync(file));
    }

    [Theory]
    [InlineData("other bytes", LinkError.Mismatch)]
    [InlineData("other hash", LinkError.Mismatch)]
    [InlineData("shorter", LinkError.Mismatch)]
    [InlineData("cut off", LinkError.Disconnected)]
    public async Task A_file_that_is_not_the_announced_one_is_refused(string kind, LinkError expected)
    {
        var data = Samples.Png();
        var other = Samples.Png(5, 5);
        Answer Send(long id, byte[] content, int bytes, string sha) =>
            FakeDevice.Ok(id, new JsonObject { ["bytes"] = bytes, ["sha256"] = sha }, content);
        using var device = new FakeDevice
        {
            On = (op, _, id) => op != "file" ? null : kind switch
            {
                "other bytes" => Send(id, other, other.Length, Samples.Sha(data)),
                "other hash" => Send(id, data, data.Length, Samples.Sha(other)),
                "shorter" => Send(id, data[..^1], data.Length - 1, Samples.Sha(data)),
                _ => Send(id, data[..10], data.Length, Samples.Sha(data)) with { Close = true },
            },
        };
        device.Files.Add((Name, data));
        await using var pc = await device.ConnectAsync();
        var file = Assert.Single(await pc.ResultsAsync());
        Assert.Equal(expected, (await Assert.ThrowsAsync<LinkException>(() => pc.FileAsync(file))).Error);
    }

    [Theory]
    [InlineData("signature only")]
    [InlineData("too wide")]
    [InlineData("too many pixels")]
    [InlineData("no end")]
    [InlineData("tail")]
    [InlineData("not a png")]
    public async Task A_picture_must_be_a_whole_PNG_of_a_screen_size(string kind)
    {
        var data = kind switch
        {
            "signature only" => Samples.Png()[..8],
            "too wide" => Samples.Png(9000, 10),
            "too many pixels" => Samples.Png(8000, 8000),
            "no end" => Samples.Png()[..^12],
            "tail" => [.. Samples.Png(), 0],
            _ => "MZ, not a picture"u8.ToArray(),
        };
        using var device = new FakeDevice();
        device.Files.Add((Name, data));
        await using var pc = await device.ConnectAsync();
        var file = Assert.Single(await pc.ResultsAsync());
        Assert.Equal(LinkError.Protocol, (await Assert.ThrowsAsync<LinkException>(() => pc.FileAsync(file))).Error);
    }

    [Fact]
    public async Task The_current_screen_comes_as_a_picture_and_a_private_screen_does_not()
    {
        var data = Samples.Png();
        var hidden = false;
        using var device = new FakeDevice
        {
            On = (op, _, id) => op != "picture" ? null : hidden
                ? FakeDevice.Refuse(id, "private")
                : FakeDevice.Ok(id, new JsonObject { ["name"] = Name, ["bytes"] = data.Length, ["sha256"] = Samples.Sha(data) }, data),
        };
        await using var pc = await device.ConnectAsync();
        var picture = await pc.PictureAsync();
        Assert.Equal(Name, picture.Name);
        Assert.Equal(data, picture.Png);

        hidden = true;
        Assert.Equal(LinkError.Private, (await Assert.ThrowsAsync<LinkException>(() => pc.PictureAsync())).Error);
    }

    [Fact]
    public async Task A_refusal_leaves_the_connection_in_place()
    {
        using var device = new FakeDevice { On = (op, _, id) => op == "start" ? FakeDevice.Refuse(id, "busy") : null };
        await using var pc = await device.ConnectAsync();
        Assert.Equal(LinkError.Busy, (await Assert.ThrowsAsync<LinkException>(() => pc.StartAsync("all"))).Error);
        await pc.CancelAsync();
        Assert.Equal((1, LinkState.Connected), (device.Connections, pc.State));
        Assert.Equal("all", (string)device.Requests.First(r => (string)r["op"]! == "start")["what"]!);
    }

    [Fact]
    public async Task Status_changes_are_told_once_each_and_not_on_the_callers_thread()
    {
        using var device = new FakeDevice();
        await using var pc = await device.ConnectAsync(Samples.Settings);
        var seen = new ConcurrentQueue<(long Revision, bool Pool)>();
        pc.StatusChanged += s => seen.Enqueue((s.Revision, Thread.CurrentThread.IsThreadPoolThread));
        pc.StatusChanged += _ => throw new InvalidOperationException("a screen's fault");

        await Until(() => device.Ops.Count(o => o == "status") >= 4);
        Assert.Empty(seen);
        device.Status = FakeDevice.NewStatus(2);
        await Until(() => !seen.IsEmpty);
        var asked = device.Ops.Count(o => o == "status");
        await Until(() => device.Ops.Count(o => o == "status") >= asked + 3);

        Assert.Equal([(2L, true)], seen);
        Assert.Equal(2, pc.Status.Revision);
    }

    private static ConcurrentQueue<(LinkState State, LinkError? Error)> Watch(LinkedPc pc)
    {
        var states = new ConcurrentQueue<(LinkState, LinkError?)>();
        pc.StateChanged += (s, e) => states.Enqueue((s, e));
        return states;
    }

    [Fact]
    public async Task A_lost_connection_is_made_again_with_the_same_code()
    {
        using var device = new FakeDevice();
        await using var pc = await device.ConnectAsync(Samples.Settings);
        var states = Watch(pc);
        device.DropAll();
        await Until(() => states.Any(s => s.State == LinkState.Connected));

        Assert.Equal([LinkState.Reconnecting, LinkState.Connected], states.Select(s => s.State));
        Assert.Equal((2, 0), (device.Connections, device.WrongCodes));
        await pc.CancelAsync();
    }

    [Fact]
    public async Task A_code_the_device_no_longer_takes_is_never_tried_twice()
    {
        using var device = new FakeDevice();
        await using var pc = await device.ConnectAsync(Samples.Settings);
        var states = Watch(pc);
        device.Code = "00000001";
        device.DropAll();
        await Until(() => states.Any(s => s.State == LinkState.Closed));
        await Task.Delay(300);

        Assert.Equal((2, 1), (device.Connections, device.WrongCodes));
        Assert.Equal((LinkState.Closed, LinkError.WrongCode), states.Last());
        Assert.Equal(LinkError.Closed, (await Assert.ThrowsAsync<LinkException>(() => pc.CancelAsync())).Error);
    }

    [Fact]
    public async Task Reconnecting_gives_up_after_the_set_number_of_tries()
    {
        var refuse = false;
        using var device = new FakeDevice { On = (_, _, _) => refuse ? Answer.Drop : null };
        await using var pc = await device.ConnectAsync(Samples.Settings);
        var states = Watch(pc);
        refuse = true;
        await Until(() => states.Any(s => s.State == LinkState.Closed));
        await Task.Delay(300);

        Assert.Equal(1 + Samples.Settings.ReconnectWaits.Count, device.Connections);
        Assert.Equal(LinkState.Closed, pc.State);
    }

    [Fact]
    public async Task A_request_that_gets_no_answer_times_out_and_the_connection_is_remade()
    {
        using var device = new FakeDevice { On = (op, _, _) => op == "start" ? Answer.Silent : null };
        var settings = Samples.Settings with { Request = TimeSpan.FromSeconds(1) };
        await using var pc = await device.ConnectAsync(settings);
        Assert.Equal(LinkError.Timeout, (await Assert.ThrowsAsync<LinkException>(() => pc.StartAsync("all"))).Error);
        await Until(() => pc.State == LinkState.Connected && device.Connections == 2);
    }

    [Fact]
    public async Task A_cancelled_request_throws_as_cancelled_and_the_connection_is_remade()
    {
        using var device = new FakeDevice { On = (op, _, _) => op == "results" ? Answer.Silent : null };
        await using var pc = await device.ConnectAsync(Samples.Settings);
        using var cancel = new CancellationTokenSource();
        var results = pc.ResultsAsync(cancel.Token);
        await Until(() => device.Ops.Contains("results"));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => results);
        await Until(() => pc.State == LinkState.Connected && device.Connections == 2);
    }

    [Fact]
    public async Task Closing_says_bye_once_and_nothing_more_is_asked()
    {
        using var device = new FakeDevice();
        var pc = await device.ConnectAsync(Samples.Settings);
        var states = Watch(pc);
        await pc.DisposeAsync();
        await pc.DisposeAsync();
        await Task.Delay(300);

        Assert.Equal("bye", device.Ops.Last());
        Assert.Equal(1, device.Ops.Count(o => o == "bye"));
        Assert.Equal(1, device.Connections);
        Assert.Empty(states);
        Assert.Equal(LinkError.Closed, (await Assert.ThrowsAsync<LinkException>(() => pc.CancelAsync())).Error);
    }
}

using System.Text.Json.Nodes;

namespace PcMieru.Link.Tests;

/// <summary>Erasing another PC: what the device says is not trusted, and the request goes out once or not at all.</summary>
public sealed class EraseTests : IDisposable
{
    private static readonly string IdA = new('a', 32);
    private static readonly string IdB = new('b', 32);

    private readonly FakeDevice _device = new() { Mode = "erase" };
    private readonly string _folder = Directory.CreateTempSubdirectory("pcm-link-erase-").FullName;

    public EraseTests() => _device.Status = Status(IdA);

    public void Dispose()
    {
        _device.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static JsonObject Drive() => new() { ["model"] = "Contoso SSD", ["gb"] = 512.1, ["serialLast4"] = "0000", ["method"] = "overwrite" };

    private static JsonObject Done(string verdict = "failed") => new() { ["drive"] = Drive(), ["verdict"] = verdict, ["at"] = "2026-01-01 00:00:00", ["warnings"] = new JsonArray() };

    private static JsonObject Status(string? permit, int seconds = 7200)
    {
        var status = FakeDevice.NewStatus(1);
        status["erase"] = new JsonObject
        {
            ["permit"] = permit is null ? null : new JsonObject { ["id"] = permit, ["drive"] = Drive(), ["seconds"] = seconds },
            ["running"] = null,
            ["done"] = new JsonArray(Done()),
        };
        return status;
    }

    private int Erases => _device.Ops.Count(op => op == "erase");

    [Fact]
    public async Task The_mode_and_the_erase_state_are_read()
    {
        await using var pc = await _device.ConnectAsync();

        Assert.Equal(LinkMode.Erase, pc.Info.Mode);
        var erase = pc.Status.Erase!;
        Assert.Equal(new LinkPermit(IdA, new LinkDrive("Contoso SSD", 512.1, "0000", "overwrite"), 7200), erase.Permit);
        Assert.Null(erase.Running);
        Assert.Equal(LinkVerdict.Failed, Assert.Single(erase.Done).Verdict);
    }

    [Fact]
    public async Task What_the_person_has_to_know_is_read_with_the_verdict()
    {
        var done = Done();
        done["warnings"] = new JsonArray("stillRunning", "passwordLeft", "readOnlyNotRestored");
        var status = Status(null);
        status["erase"]!["done"] = new JsonArray(Done("completed"), done);
        _device.Status = status;
        await using var pc = await _device.ConnectAsync();

        Assert.Equal(
            [LinkEraseWarnings.None, LinkEraseWarnings.StillRunning | LinkEraseWarnings.PasswordLeft | LinkEraseWarnings.ReadOnlyNotRestored],
            pc.Status.Erase!.Done.Select(d => d.Warnings));
        Assert.Equal("2026-01-01 00:00:00", pc.Status.Erase.Done[0].At);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Erase")]
    [InlineData("wipe")]
    public async Task A_missing_or_unknown_mode_is_refused(string? mode)
    {
        _device.Mode = mode;
        _device.Status = FakeDevice.NewStatus(1); // no erase state, so only the mode itself is wrong
        var e = await Assert.ThrowsAsync<LinkException>(() => _device.ConnectAsync());
        Assert.Equal(LinkError.Protocol, e.Error);
    }

    public static TheoryData<string> Strange() =>
    [
        "check with erase", "erase without", "no permit", "upper id", "short id", "long serial", "gb text", "gb negative",
        "method", "no model", "verdict", "too many", "seconds", "running text",
        "no warnings", "warnings text", "warning number", "unknown warning",
    ];

    [Theory]
    [MemberData(nameof(Strange))]
    public async Task A_strange_erase_state_is_refused(string what)
    {
        var status = Status(IdA);
        var erase = status["erase"]!;
        var permit = erase["permit"]!;
        var drive = permit["drive"]!.AsObject();
        switch (what)
        {
            case "check with erase": _device.Mode = "check"; break;
            case "erase without": status.Remove("erase"); break;
            case "no permit": erase.AsObject().Remove("permit"); break;
            case "upper id": permit["id"] = new string('A', 32); break;
            case "short id": permit["id"] = new string('a', 31); break;
            case "long serial": drive["serialLast4"] = "00000"; break;
            case "gb text": drive["gb"] = "512"; break;
            case "gb negative": drive["gb"] = -1; break;
            case "method": drive["method"] = "magic"; break;
            case "no model": drive.Remove("model"); break;
            case "verdict": erase["done"] = new JsonArray(Done("passed")); break;
            case "too many": erase["done"] = new JsonArray([.. Enumerable.Range(0, 33).Select(_ => (JsonNode)Done())]); break;
            case "seconds": permit["seconds"] = -1; break;
            case "running text": erase["running"] = "yes"; break;
            case "no warnings": erase["done"]![0]!.AsObject().Remove("warnings"); break;
            case "warnings text": erase["done"]![0]!["warnings"] = "stillRunning"; break;
            case "warning number": erase["done"]![0]!["warnings"] = new JsonArray(1); break;
            case "unknown warning": erase["done"]![0]!["warnings"] = new JsonArray("stillrunning"); break;
        }

        _device.Status = status;
        var e = await Assert.ThrowsAsync<LinkException>(() => _device.ConnectAsync());
        Assert.Equal(LinkError.Protocol, e.Error);
    }

    [Fact]
    public async Task The_seconds_left_are_no_change_and_another_permit_is_one()
    {
        await using var pc = await _device.ConnectAsync(Samples.Settings);
        var changes = 0;
        pc.StatusChanged += _ => Interlocked.Increment(ref changes);

        _device.Status = Status(IdA, 7100);
        await Polls(3);
        Assert.Equal(0, changes);

        _device.Status = Status(IdB, 7100);
        await Polls(3);
        Assert.Equal(1, changes);
        Assert.Equal(IdB, pc.Status.Erase!.Permit!.Id);
    }

    private async Task Polls(int more)
    {
        var until = _device.Ops.Count(op => op == "status") + more;
        for (var i = 0; i < 600 && _device.Ops.Count(op => op == "status") < until; i++)
        {
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Erase_is_sent_with_the_permit_and_an_old_or_missing_permit_is_not_sent()
    {
        await using var pc = await _device.ConnectAsync();
        var permit = pc.Status.Erase!.Permit!;

        foreach (var wrong in new[] { permit with { Id = IdB }, permit with { Id = "" } })
        {
            Assert.Equal(LinkError.NotAllowed, (await Assert.ThrowsAsync<LinkException>(() => pc.EraseAsync(wrong))).Error);
        }

        Assert.Equal(0, Erases);
        await pc.EraseAsync(permit);
        var sent = _device.Requests.Single(r => (string)r["op"]! == "erase");
        Assert.Equal(IdA, (string)sent["permit"]!);
        Assert.Equal(System.Text.Json.JsonValueKind.Number, sent["id"]!.GetValueKind()); // the request number stays its own
    }

    [Fact]
    public async Task A_permit_that_is_gone_is_not_sent()
    {
        _device.Status = Status(null);
        await using var pc = await _device.ConnectAsync();

        var permit = new LinkPermit(IdA, new LinkDrive(null, null, null, null), 1);
        Assert.Equal(LinkError.NotAllowed, (await Assert.ThrowsAsync<LinkException>(() => pc.EraseAsync(permit))).Error);
        Assert.Equal(0, Erases);
    }

    [Theory]
    [InlineData("notAllowed", LinkError.NotAllowed)]
    [InlineData("busy", LinkError.Busy)]
    public async Task A_refusal_means_that_it_did_not_start(string word, LinkError expected)
    {
        _device.On = (op, _, id) => op == "erase" ? FakeDevice.Refuse(id, word) : null;
        await using var pc = await _device.ConnectAsync();

        var e = await Assert.ThrowsAsync<LinkException>(() => pc.EraseAsync(pc.Status.Erase!.Permit!));
        Assert.Equal(expected, e.Error);
    }

    [Fact]
    public async Task A_failure_after_it_began_is_not_called_a_refusal()
    {
        _device.On = (op, _, id) => op == "erase" ? FakeDevice.Refuse(id, "failed") : null;
        await using var pc = await _device.ConnectAsync();

        var e = await Assert.ThrowsAsync<LinkException>(() => pc.EraseAsync(pc.Status.Erase!.Permit!));
        Assert.Equal(LinkError.StartUnknown, e.Error);
        Assert.Equal(1, Erases);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_or_missing_answer_is_not_known_and_is_not_sent_again(bool drop)
    {
        _device.On = (op, _, _) => op != "erase" ? null : drop ? Answer.Drop : Answer.Silent;
        await using var pc = await _device.ConnectAsync(Samples.Settings with { Request = TimeSpan.FromSeconds(1) });

        var e = await Assert.ThrowsAsync<LinkException>(() => pc.EraseAsync(pc.Status.Erase!.Permit!));
        Assert.Equal(LinkError.StartUnknown, e.Error);
        await Polls(4); // connected again, and still only the one request
        Assert.Equal(1, Erases);
    }

    [Fact]
    public async Task A_connection_lost_before_sending_is_not_called_unknown()
    {
        _device.On = (op, _, _) => op == "results" ? Answer.Drop : null;
        await using var pc = await _device.ConnectAsync();
        var permit = pc.Status.Erase!.Permit!;
        _device.StopListening();
        await Assert.ThrowsAsync<LinkException>(() => pc.ResultsAsync());

        var e = await Assert.ThrowsAsync<LinkException>(() => pc.EraseAsync(permit));
        Assert.Contains(e.Error, new[] { LinkError.Disconnected, LinkError.Closed });
        Assert.Equal(0, Erases);
    }

    [Fact]
    public async Task Records_are_saved_and_nothing_is_overwritten()
    {
        const string record = "pcm-erase-20260101-000000.json";
        const string screen = "pcm-screen-20260101-000001.png";
        _device.Files.Add((record, "{}"u8.ToArray()));
        _device.Files.Add((screen, Samples.Png()));
        _device.Files.Add(("pcm-record-20260101-000002.json", "{}"u8.ToArray()));
        await using var pc = await _device.ConnectAsync();

        var first = await pc.SaveRecordsAsync(_folder);
        Assert.Equal([record, screen], first.Written);
        Assert.Equal(Path.Combine(_folder, "記録"), first.Folder);
        Assert.Equal([record, screen], Directory.GetFiles(first.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        var again = await pc.SaveRecordsAsync(_folder);
        Assert.Empty(again.Written);
        Assert.Equal([record, screen], again.Kept);
        Assert.Empty(again.Missing);

        File.WriteAllText(Path.Combine(first.Folder, record), "[]"); // same length, different content
        var changed = await pc.SaveRecordsAsync(_folder);
        Assert.Equal([new ListingMissing(record, ListingMissingReason.Different)], changed.Missing);
        Assert.Equal("[]", File.ReadAllText(Path.Combine(first.Folder, record)));
    }
}

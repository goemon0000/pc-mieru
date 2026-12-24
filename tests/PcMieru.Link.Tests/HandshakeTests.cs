using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcMieru.Link.Tests;

public sealed class HandshakeTests
{
    [Fact]
    public void Both_halves_give_the_bytes_of_the_shared_samples()
    {
        var samples = JsonDocument.Parse(File.ReadAllText(Path.Combine(Samples.Root, "tests", "Shared", "usb-link", "srp.json")))
            .RootElement.EnumerateArray().ToArray();
        Assert.Equal(3, samples.Length);
        foreach (var s in samples)
        {
            byte[] Bytes(string name) => Convert.FromHexString(s.GetProperty(name).GetString()!);
            BigInteger Number(string name) => new(Bytes(name), isUnsigned: true, isBigEndian: true);
            var code = s.GetProperty("code").GetString()!;

            Assert.Equal(Bytes("clientPublicHex"), Srp.Public(Number("clientSecretHex")));
            var (client, server) = Srp.Answer(
                code, Bytes("certificateHex"), Number("clientSecretHex"), Bytes("saltHex"), Bytes("serverPublicHex"));
            Assert.Equal(Bytes("clientProofHex"), client);
            Assert.Equal(Bytes("serverProofHex"), server);

            var device = new SrpDevice(code, Bytes("certificateHex"), Bytes("saltHex"), Number("serverSecretHex"));
            Assert.Equal(Bytes("serverPublicHex"), device.Public);
            Assert.Equal(server, device.Check(Bytes("clientPublicHex"), client));
        }
    }

    [Fact]
    public void A_server_public_value_outside_the_group_is_refused()
    {
        foreach (var bad in new[] { new byte[384], Enumerable.Repeat((byte)0xFF, 384).ToArray(), [1, 2, 3] })
        {
            var e = Assert.Throws<LinkException>(() => Srp.Answer("12345678", [1], 5, new byte[16], bad));
            Assert.Equal(LinkError.Protocol, e.Error);
        }
    }

    [Fact]
    public async Task Connecting_proves_both_sides_and_reads_who_it_is()
    {
        using var device = new FakeDevice();
        await using var pc = await device.ConnectAsync();

        Assert.Equal(("0.3.0", "Contoso", "Book 14"), (pc.Info.Version, pc.Info.Vendor, pc.Info.Product));
        Assert.Equal([new LinkModule("display", "Screen", true)], pc.Info.Modules);
        Assert.Equal(LinkRecordStatus.Passed, pc.Status.Records["display"]);
        Assert.Equal(["hello", "status"], device.Ops);
        Assert.Equal("ja", (string)device.Requests.First()["language"]!);
    }

    private static async Task<LinkException> Refused(FakeDevice device, LinkSettings? settings = null, string code = FakeDevice.RightCode) =>
        await Assert.ThrowsAsync<LinkException>(() => device.ConnectAsync(settings, code));

    [Fact]
    public async Task A_wrong_code_is_asked_once_and_the_code_is_in_no_message()
    {
        using var device = new FakeDevice();
        var e = await Refused(device, Samples.Settings, "87654321");
        await Task.Delay(300);

        Assert.Equal(LinkError.WrongCode, e.Error);
        Assert.DoesNotContain("87654321", e.ToString(), StringComparison.Ordinal);
        Assert.Equal((1, 1), (device.Connections, device.WrongCodes));
        Assert.Empty(device.Requests);
    }

    [Theory]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("1234567a")]
    [InlineData("１２３４５６７８")]
    public async Task A_code_that_is_not_eight_digits_is_not_sent(string code)
    {
        using var device = new FakeDevice();
        Assert.Equal(LinkError.BadCode, (await Refused(device, code: code)).Error);
        Assert.Equal(0, device.Connections);
    }

    [Fact]
    public async Task A_PC_in_the_middle_that_passes_the_proofs_on_fails()
    {
        using var device = new FakeDevice { Relayed = true };
        Assert.Equal(LinkError.WrongCode, (await Refused(device)).Error);
        Assert.Empty(device.Requests);
    }

    [Fact]
    public async Task Nothing_is_asked_of_a_device_whose_proof_is_wrong()
    {
        using var device = new FakeDevice { Forges = true };
        Assert.Equal(LinkError.NotTheDevice, (await Refused(device)).Error);
        await Task.Delay(200);
        Assert.Empty(device.Requests);
    }

    [Theory]
    [InlineData("""{"error":"inUse"}""", LinkError.InUse)]
    [InlineData("""{"error":"version"}""", LinkError.Version)]
    [InlineData("""{"error":"surprise"}""", LinkError.Protocol)]
    [InlineData("""{"format":"pcmieru-link/2"}""", LinkError.Version)]
    [InlineData("""{"format":"pcmieru-link/1","salt":"00","b":"00"}""", LinkError.Protocol)]
    [InlineData("""{"format":"pcmieru-link/1"}""", LinkError.Protocol)]
    [InlineData("not json", LinkError.Protocol)]
    public async Task A_bad_greeting_ends_the_connection(string greeting, LinkError expected)
    {
        using var device = new FakeDevice { Greeting = _ => FakeDevice.Frame(greeting) };
        Assert.Equal(expected, (await Refused(device)).Error);
    }

    [Fact]
    public async Task A_greeting_with_a_zero_public_value_ends_the_connection()
    {
        using var device = new FakeDevice
        {
            Greeting = g =>
            {
                g["b"] = new string('0', 768);
                return FakeDevice.Frame(g.ToJsonString());
            },
        };
        Assert.Equal(LinkError.Protocol, (await Refused(device)).Error);
    }

    [Fact]
    public async Task A_device_that_stays_silent_times_out()
    {
        using var device = new FakeDevice { Greeting = _ => [] };
        var settings = Samples.Quiet with { Connect = TimeSpan.FromSeconds(1) };
        Assert.Equal(LinkError.Timeout, (await Refused(device, settings)).Error);
    }

    [Fact]
    public async Task A_port_where_nothing_listens_is_unreachable()
    {
        using var device = new FakeDevice();
        device.StopListening();
        Assert.Equal(LinkError.Unreachable, (await Refused(device)).Error);
    }

    [Fact]
    public async Task The_product_entry_point_does_not_go_to_loopback()
    {
        using var device = new FakeDevice();
        var e = await Assert.ThrowsAsync<LinkException>(
            () => LinkedPc.ConnectAsync("127.0.0.1", device.Port, FakeDevice.RightCode, LinkLanguage.English));
        Assert.Equal(LinkError.NotPrivateAddress, e.Error);
        Assert.Equal(0, device.Connections);
        Assert.False(LinkSettings.Product.AllowLoopback);
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.1")]
    [InlineData("192.168.1.20")]
    [InlineData("169.254.10.2")]
    public void Private_addresses_pass(string address) => Assert.Equal(address, LinkAddress.Require(address, false).ToString());

    [Theory]
    [InlineData("8.8.8.8", LinkError.NotPrivateAddress)]
    [InlineData("172.15.0.1", LinkError.NotPrivateAddress)]
    [InlineData("172.32.0.1", LinkError.NotPrivateAddress)]
    [InlineData("192.169.0.1", LinkError.NotPrivateAddress)]
    [InlineData("169.253.0.1", LinkError.NotPrivateAddress)]
    [InlineData("100.64.0.1", LinkError.NotPrivateAddress)]
    [InlineData("127.0.0.1", LinkError.NotPrivateAddress)]
    [InlineData("0.0.0.0", LinkError.NotPrivateAddress)]
    [InlineData("pc.local", LinkError.BadAddress)]
    [InlineData("10.0.0", LinkError.BadAddress)]
    [InlineData("10.1", LinkError.BadAddress)]
    [InlineData("10.0.0.010", LinkError.BadAddress)]
    [InlineData("0x0A.0.0.1", LinkError.BadAddress)]
    [InlineData("10.0.0.256", LinkError.BadAddress)]
    [InlineData("10.0.0.1 ", LinkError.BadAddress)]
    [InlineData("::ffff:10.0.0.1", LinkError.BadAddress)]
    [InlineData("１０.0.0.1", LinkError.BadAddress)]
    public void Other_addresses_and_other_spellings_do_not(string address, LinkError expected) =>
        Assert.Equal(expected, Assert.Throws<LinkException>(() => LinkAddress.Require(address, false)).Error);

    /// <summary>The first status is read during the connect, so a bad one shows as the connect failing.</summary>
    [Theory]
    [InlineData("zero length")]
    [InlineData("too long")]
    [InlineData("broken json")]
    [InlineData("array")]
    [InlineData("deep")]
    [InlineData("duplicate key")]
    [InlineData("bad utf8")]
    [InlineData("lone surrogate")]
    [InlineData("other id")]
    [InlineData("stray bytes")]
    [InlineData("long text")]
    [InlineData("unknown record")]
    [InlineData("bad record key")]
    [InlineData("fraction")]
    [InlineData("missing field")]
    [InlineData("negative revision")]
    [InlineData("ok is text")]
    public async Task A_bad_answer_is_refused(string kind)
    {
        using var device = new FakeDevice { On = (op, _, id) => op == "status" ? Bad(kind, id) : null };
        Assert.Equal(LinkError.Protocol, (await Refused(device)).Error);
    }

    private static Answer Bad(string kind, long id)
    {
        Answer Changed(Action<JsonObject> change)
        {
            var status = FakeDevice.NewStatus(1);
            status["id"] = id;
            status["ok"] = true;
            change(status);
            return new Answer(FakeDevice.Frame(status.ToJsonString()));
        }

        var good = Changed(_ => { });
        var text = System.Text.Encoding.UTF8.GetString(good.Raw.AsSpan(4));
        return kind switch
        {
            "zero length" => new Answer([0, 0, 0, 0]),
            "too long" => new Answer(FakeDevice.Frame(text[..^1] + ",\"x\":\"" + new string('a', 256 * 1024) + "\"}")),
            "broken json" => new Answer(FakeDevice.Frame(text[..^1])),
            "array" => new Answer(FakeDevice.Frame("[]")),
            "deep" => new Answer(FakeDevice.Frame(text[..^1] + ",\"x\":[[[[[[[[[[1]]]]]]]]]]}")),
            "duplicate key" => new Answer(FakeDevice.Frame(text[..^1] + ",\"busy\":true}")),
            "bad utf8" => new Answer(FakeDevice.Frame([.. good.Raw.AsSpan(4, good.Raw.Length - 5), .. ",\"x\":\""u8, 0xFF, .. "\"}"u8])),
            "lone surrogate" => new Answer(FakeDevice.Frame(text[..^1] + ",\"x\":\"\\ud800\"}")),
            "other id" => Changed(s => s["id"] = id + 1),
            "stray bytes" => Changed(s => s["bytes"] = 4),
            "long text" => Changed(s => s["job"] = new JsonObject { ["what"] = "all", ["fraction"] = 0.5, ["text"] = new string('a', 501) }),
            "unknown record" => Changed(s => s["records"] = new JsonObject { ["display"] = "great" }),
            "bad record key" => Changed(s => s["records"] = new JsonObject { ["a b"] = "passed" }),
            "fraction" => Changed(s => s["job"] = new JsonObject { ["what"] = "all", ["fraction"] = 2, ["text"] = "" }),
            "missing field" => Changed(s => s.Remove("saved")),
            "negative revision" => Changed(s => s["revision"] = -1),
            "ok is text" => Changed(s => s["ok"] = "yes"),
            _ => throw new ArgumentException(kind),
        };
    }

    [Fact]
    public async Task An_answer_that_stops_half_way_is_a_lost_connection()
    {
        using var device = new FakeDevice { On = (op, _, _) => op == "status" ? new Answer([0, 0, 0, 90, (byte)'{'], Close: true) : null };
        Assert.Equal(LinkError.Disconnected, (await Refused(device)).Error);
    }

    [Fact]
    public async Task Control_and_direction_marks_in_shown_text_become_spaces()
    {
        using var device = new FakeDevice();
        device.Status = FakeDevice.NewStatus(1, new JsonObject { ["what"] = "all", ["fraction"] = null, ["text"] = "a\nb‮c" });
        await using var pc = await device.ConnectAsync();
        Assert.Equal(new LinkJob("all", null, "a b c"), pc.Status.Job);
    }
}

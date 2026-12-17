using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcMieru.Core.Tests;

public class ValueAndKeyTests
{
    [Fact]
    public void Default_value_is_not_collected_never_a_measurement()
    {
        Value<long> v = default;
        Assert.Equal(ValueStatus.NotCollected, v.Status);
        Assert.False(v.IsOk);
        Assert.False(v.TryGet(out _));
        Assert.Equal(-1, v.GetOr(-1));
    }

    [Fact]
    public void Ok_value_serializes_with_value_status_and_source()
    {
        var node = PcMieruJson.ToNode(Value.Ok(42L, "test"))!.AsObject();
        Assert.Equal(42, node["value"]!.GetValue<long>());
        Assert.Equal("ok", node["status"]!.GetValue<string>());
        Assert.Equal("test", node["source"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(ValueStatus.NotCollected, "notCollected")]
    [InlineData(ValueStatus.Unsupported, "unsupported")]
    [InlineData(ValueStatus.Denied, "denied")]
    [InlineData(ValueStatus.Timeout, "timeout")]
    [InlineData(ValueStatus.Error, "error")]
    [InlineData(ValueStatus.Gone, "gone")]
    public void A_missing_value_never_carries_a_value_and_never_reads_as_zero(ValueStatus status, string wire)
    {
        var node = PcMieruJson.ToNode(Value.Missing<long>(status, "test", "why"))!.AsObject();
        Assert.False(node.ContainsKey("value"));
        Assert.Equal(wire, node["status"]!.GetValue<string>());
        Assert.Equal("why", node["detail"]!.GetValue<string>());

        var back = PcMieruJson.Deserialize<Value<long>>(node.ToJsonString());
        Assert.Equal(status, back.Status);
        Assert.False(back.TryGet(out _));
    }

    [Fact]
    public void Value_round_trips_for_string_bool_and_enum()
    {
        Assert.Equal("x", PcMieruJson.Deserialize<Value<string>>(PcMieruJson.Serialize(Value.Ok("x", "s"))).Data);
        Assert.True(PcMieruJson.Deserialize<Value<bool>>(PcMieruJson.Serialize(Value.Ok(true, "s"))).Data);
        var processState = PcMieruJson.Deserialize<Value<ProcessState>>(PcMieruJson.Serialize(Value.Ok(ProcessState.Suspended, "s")));
        Assert.Equal(ProcessState.Suspended, processState.Data);
    }

    [Fact]
    public void A_value_whose_json_says_ok_without_a_value_is_refused()
    {
        Assert.ThrowsAny<JsonException>(() => PcMieruJson.Deserialize<Value<long>>("""{"status":"ok","source":"x"}"""));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void A_status_outside_the_enum_is_written_as_an_error_not_thrown_on(int number)
    {
        var node = PcMieruJson.ToNode(new Value<long>(0, (ValueStatus)number, "test", "odd"))!.AsObject();
        Assert.Equal("error", node["status"]!.GetValue<string>());
        Assert.False(node.ContainsKey("value"));
        Assert.Equal("odd", node["detail"]!.GetValue<string>());
    }

    [Fact]
    public void The_hardware_detail_status_name_agrees_with_the_wire_name_and_writes_an_unknown_status_as_error()
    {
        foreach (var status in Enum.GetValues<ValueStatus>())
        {
            var wire = PcMieruJson.ToNode(Value.Missing<long>(status == ValueStatus.Ok ? ValueStatus.Error : status, "test"))!.AsObject()["status"]!.GetValue<string>();
            var expected = status == ValueStatus.Ok ? "ok" : wire;
            Assert.Equal(expected, PcMieru.Core.Hardware.HardwareDetailFields.StatusName(status));
        }

        Assert.Equal("error", PcMieru.Core.Hardware.HardwareDetailFields.StatusName((ValueStatus)7));
        Assert.Equal("error", PcMieru.Core.Hardware.HardwareDetailFields.StatusName((ValueStatus)(-1)));
    }

    [Theory]
    [InlineData("""{"status":1,"source":"x"}""")]
    [InlineData("""{"status":true,"source":"x"}""")]
    [InlineData("""{"status":null,"source":"x"}""")]
    [InlineData("""{"status":["ok"],"source":"x"}""")]
    public void A_status_that_is_not_a_string_is_a_json_error_not_an_invalid_operation(string json)
    {
        // The serializer would turn the converter's own InvalidOperationException into a JsonException too (with a message about the converter);
        // the explicit check is what gives the reader a message that says what is wrong with the status.
        var error = Assert.ThrowsAny<JsonException>(() => PcMieruJson.Deserialize<Value<long>>(json));
        Assert.Contains("status of a value must be a string", error.Message);
    }

    [Fact]
    public void Map_on_a_value_that_is_there_applies_the_function_and_keeps_the_source()
    {
        var mapped = Value.Ok(20L, "src").Map(n => n + 1);
        Assert.Equal(ValueStatus.Ok, mapped.Status);
        Assert.Equal(21L, mapped.Data);
        Assert.Equal("src", mapped.Source);
    }

    [Fact]
    public void Map_returning_null_is_refused_loudly_like_Value_Ok_not_turned_into_a_value()
    {
        // Decision of the 12-17 audit (4c): a null from the function is a bug in the caller. Value.Ok(null) already refuses it, and Map keeps that
        // rule instead of quietly handing back an "error" the caller never asked for. This test pins the behaviour.
        Assert.Throws<ArgumentNullException>(() => Value.Ok(1L, "src").Map<string>(static _ => null!));
        Assert.Throws<ArgumentNullException>(() => Value.Ok("x", "src").Map<string>(static _ => null!));
    }

    [Fact]
    public void Map_on_a_missing_value_does_not_call_the_function_and_keeps_status_and_detail()
    {
        var called = false;
        var mapped = Value.Denied<long>("src", "no access").Map(n =>
        {
            called = true;
            return n;
        });
        Assert.False(called);
        Assert.Equal(ValueStatus.Denied, mapped.Status);
        Assert.Equal("no access", mapped.Detail);
    }

    [Fact]
    public void Value_of_an_unregistered_type_fails_loudly_not_silently()
    {
        Assert.ThrowsAny<NotSupportedException>(() => PcMieruJson.Serialize(Value.Ok(Guid.NewGuid(), "x")));
    }

    [Fact]
    public void Process_key_parses_formats_and_serializes_as_a_string()
    {
        var key = new ProcessKey(1234, 133_800_000_000_000_000);
        Assert.Equal("1234:133800000000000000", key.ToString());
        Assert.True(ProcessKey.TryParse(key.ToString(), out var back));
        Assert.Equal(key, back);
        Assert.Equal("\"1234:133800000000000000\"", PcMieruJson.Serialize(key));
        Assert.Equal(key, PcMieruJson.Deserialize<ProcessKey>("\"1234:133800000000000000\""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234")]
    [InlineData(":5")]
    [InlineData("5:")]
    [InlineData("-1:5")]
    [InlineData("a:b")]
    [InlineData("1:2:3")]
    public void Process_key_rejects_bad_text(string text)
    {
        Assert.False(ProcessKey.TryParse(text, out _));
    }

    [Fact]
    public void Same_pid_with_a_different_start_time_is_a_different_process()
    {
        Assert.NotEqual(new ProcessKey(10, 1), new ProcessKey(10, 2));
    }

    [Fact]
    public void Serialized_json_is_valid_and_uses_camel_case_names()
    {
        var json = PcMieruJson.Serialize(Value.Ok(1L, "s"));
        Assert.Equal("value", JsonNode.Parse(json)!.AsObject().First().Key);
    }
}

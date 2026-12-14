using System.Text.Json.Nodes;
using PcMieru.Core.Reporting;

namespace PcMieru.Core.Tests;

/// <summary>
/// The redactor tells a Value&lt;T&gt; wrapper from a record by the same rule as the hardware grid: a wrapper's "status" is a string
/// (<see cref="PcMieruJson.IsValueWrapper"/>). A details record that has a member called "status" (the battery's, itself a Value) is a record.
/// </summary>
public class RedactorWrapperTests
{
    private static SimpleRedactor Create() =>
        new(new RedactionContext("Tatsuki", "TATSUKI-PC", @"C:\Users\Tatsuki"), enabled: true);

    /// <summary>A record with an object "status" at a blanked place is not a wrapper: all of it goes, not only its "value".</summary>
    [Fact]
    public void A_record_with_a_status_member_at_a_blanked_place_is_blanked_whole()
    {
        var node = JsonNode.Parse("""{"usb":[{"name":{"status":{"status":"ok","source":"s","value":"Tatsuki's key"},"value":"Tatsuki's key 2","other":"Tatsuki's key 3"}}]}""")!;

        Create().RedactJson(node);

        Assert.Equal(SimpleRedactor.Placeholder, node["usb"]![0]!["name"]!.GetValue<string>());
        Assert.DoesNotContain("Tatsuki", node.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>A record with a "status" member and a "value" member side by side: its "value" is a place of its own (path not folded).</summary>
    [Fact]
    public void A_record_with_status_and_value_members_keeps_the_path_of_its_value_member()
    {
        var node = JsonNode.Parse("""{"volumes":[{"status":{"status":"ok","source":"s","value":"x"},"value":{"label":"Tatsuki backup"}}]}""")!;

        Create().RedactJson(node);

        // "volumes[].value.label" is not "volumes[].label": the text is still cleaned by content, not blanked as a drive label.
        Assert.Equal("<user> backup", node["volumes"]![0]!["value"]!["label"]!.GetValue<string>());
    }

    /// <summary>The real drive label (a wrapper at volumes[], its value is the place) is still blanked.</summary>
    [Fact]
    public void A_real_wrapper_around_a_volume_label_is_still_blanked()
    {
        var node = JsonNode.Parse("""{"volumes":[{"label":{"status":"ok","source":"s","value":"Tatsuki backup"}}]}""")!;

        Create().RedactJson(node);

        Assert.Equal(SimpleRedactor.Placeholder, node["volumes"]![0]!["label"]!["value"]!.GetValue<string>());
    }

    /// <summary>A real wrapper at a blanked key: the value goes, and its source and detail text are cleaned by content as everywhere else.</summary>
    [Fact]
    public void A_wrapper_at_a_blanked_key_has_its_source_and_detail_cleaned_by_content()
    {
        var node = JsonNode.Parse("""{"disk":{"serialNumber":{"status":"error","source":"C:\\Users\\Tatsuki\\probe","detail":"open failed for Tatsuki on TATSUKI-PC"}}}""")!;

        Create().RedactJson(node);

        var wrapper = node["disk"]!["serialNumber"]!;
        Assert.Equal("%USERPROFILE%\\probe", wrapper["source"]!.GetValue<string>());
        Assert.Equal("open failed for <user> on <host>", wrapper["detail"]!.GetValue<string>());
    }

    [Fact]
    public void A_wrapper_at_a_blanked_key_still_loses_its_value_and_keeps_its_status()
    {
        var node = JsonNode.Parse("""{"disk":{"serialNumber":{"status":"ok","source":"WMI","value":"SN-123"}}}""")!;

        Create().RedactJson(node);

        var wrapper = node["disk"]!["serialNumber"]!;
        Assert.Equal("ok", wrapper["status"]!.GetValue<string>());
        Assert.Equal("WMI", wrapper["source"]!.GetValue<string>());
        Assert.Equal(SimpleRedactor.Placeholder, wrapper["value"]!.GetValue<string>());
    }
}

using System.Text.Json.Nodes;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests.Reporting;

/// <summary>
/// A serial number an OEM wrote into a field the report keeps as a model number (0.7.9). Two defences, both made of synthetic values only:
/// the echo check (a value that the same report holds under serialNumber is hidden wherever else it appears) and the shape check (four fields
/// that hold a model name lose a word that is shaped like a serial number). The model names a diagnosis reads must stay.
/// </summary>
public class SerialLookalikeTests
{
    private static readonly SimpleRedactor On = new(new RedactionContext("alice", "ALICE-PC", @"C:\Users\alice"), enabled: true);

    private static readonly SimpleRedactor Off = new(new RedactionContext("alice", "ALICE-PC", @"C:\Users\alice"), enabled: false);

    private const string Placeholder = "<redacted>";

    // ---- the echo check ---------------------------------------------------------------------------------------------

    private static JsonNode Machine(string systemSerial, string memorySerial, string sku, string version, string product, string bios, string partNumber, bool wrapped)
    {
        static JsonNode Text(string text, bool wrapped) =>
            wrapped ? new JsonObject { ["value"] = text, ["status"] = "ok", ["source"] = "test" } : JsonValue.Create(text)!;

        return new JsonObject
        {
            ["hardware"] = new JsonObject
            {
                ["board"] = new JsonObject
                {
                    ["product"] = Text(product, wrapped),
                    ["biosVersion"] = Text(bios, wrapped),
                    ["serialNumber"] = Text("ZZ7-NOTTHESAME", wrapped),
                    ["details"] = new JsonObject
                    {
                        ["system"] = new JsonObject
                        {
                            ["skuNumber"] = Text(sku, wrapped),
                            ["version"] = Text(version, wrapped),
                            ["serialNumber"] = Text(systemSerial, wrapped),
                        },
                    },
                },
                ["memory"] = new JsonObject
                {
                    ["modules"] = new JsonArray(new JsonObject
                    {
                        ["partNumber"] = Text(partNumber, wrapped),
                        ["serialNumber"] = Text(memorySerial, wrapped),
                    }),
                },
            },
        };
    }

    private static string Field(JsonNode redacted, string path, bool wrapped)
    {
        var node = redacted;
        foreach (var segment in path.Split('.'))
        {
            node = segment.EndsWith("[]", StringComparison.Ordinal) ? node[segment[..^2]]![0]! : node[segment]!;
        }

        return wrapped ? node["value"]!.GetValue<string>() : node.GetValue<string>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_serial_of_the_same_report_is_hidden_in_the_sku_version_product_bios_and_part_number_fields(bool wrapped)
    {
        var node = Machine(
            systemSerial: "ZQ7KMXPWRTV", memorySerial: "QQ-9X7K2M4P-0042", sku: "ZQ7KMXPWRTV", version: "Rev zq7kmxpwrtv b",
            product: "Board ZQ7KMXPWRTV", bios: "FW QQ9X7K2M4P0042", partNumber: "PN-QQ-9X7K2M4P-0042-A", wrapped: wrapped);
        On.RedactJson(node);

        Assert.Equal(Placeholder, Field(node, "hardware.board.details.system.skuNumber", wrapped)); // the whole value is the serial
        Assert.Equal("Rev <redacted> b", Field(node, "hardware.board.details.system.version", wrapped)); // another case: the rest of the field stays
        Assert.Equal("Board <redacted>", Field(node, "hardware.board.product", wrapped));
        Assert.Equal("FW <redacted>", Field(node, "hardware.board.biosVersion", wrapped)); // the dashes of the serial are not in this copy
        Assert.Equal("PN-<redacted>-A", Field(node, "hardware.memory.modules[].partNumber", wrapped));
        Assert.Equal(Placeholder, Field(node, "hardware.board.details.system.serialNumber", wrapped));
    }

    [Fact]
    public void A_value_that_holds_no_serial_of_the_report_is_not_touched()
    {
        var node = Machine(
            systemSerial: "ZQ7K2M4X9P", memorySerial: "QQ-9X7K2M4P-0042", sku: "Z840", version: "ThinkCentre M920q",
            product: "PRIME B550-PLUS", bios: "F13", partNumber: "M378A1K43DB2-CTD", wrapped: false);
        On.RedactJson(node);

        Assert.Equal("Z840", Field(node, "hardware.board.details.system.skuNumber", false));
        Assert.Equal("ThinkCentre M920q", Field(node, "hardware.board.details.system.version", false));
        Assert.Equal("PRIME B550-PLUS", Field(node, "hardware.board.product", false));
        Assert.Equal("F13", Field(node, "hardware.board.biosVersion", false));
        Assert.Equal("M378A1K43DB2-CTD", Field(node, "hardware.memory.modules[].partNumber", false));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("A1")]
    [InlineData("00000000")] // one repeated character
    [InlineData("12345")] // a short serial would match too much
    [InlineData("1234567")] // digits only and shorter than 8
    [InlineData("None")]
    [InlineData("Unknown")]
    [InlineData("To Be Filled By O.E.M.")]
    [InlineData("Default string")]
    [InlineData("System Serial Number")]
    [InlineData("Not Specified")]
    [InlineData("0123456789")]
    public void A_short_or_empty_serial_does_not_break_a_good_field(string serial)
    {
        var node = Machine(
            systemSerial: serial, memorySerial: serial, sku: "1.0", version: "To Be Filled By O.E.M.",
            product: "Default string", bios: "F13 Not Specified", partNumber: "M378A1K43DB2-CTD 1 0 00000000 12345 A1", wrapped: false);
        On.RedactJson(node);

        Assert.Equal("1.0", Field(node, "hardware.board.details.system.skuNumber", false));
        Assert.Equal("To Be Filled By O.E.M.", Field(node, "hardware.board.details.system.version", false));
        Assert.Equal("Default string", Field(node, "hardware.board.product", false));
        Assert.Equal("F13 Not Specified", Field(node, "hardware.board.biosVersion", false));
        Assert.Equal("M378A1K43DB2-CTD 1 0 00000000 12345 A1", Field(node, "hardware.memory.modules[].partNumber", false));
    }

    [Theory]
    [InlineData("PF/2A#41XK9", "PF/2A#41XK9")]
    [InlineData("PF/2A#41XK9", "pf2a41xk9")]
    [InlineData("AB1 - 12CD", "AB1 - 12CD")]
    [InlineData("AB1 - 12CD", "AB1-12CD")]
    public void A_serial_with_unusual_separators_is_found_as_the_maker_wrote_it(string serial, string echo)
    {
        var matcher = SerialMatcher.FromSerials([serial]);
        Assert.Equal("Board <redacted> b", matcher.ScrubField("hardware.board.biosVersion", "Board " + echo + " b", Placeholder));
        Assert.Equal("PF/2A model", matcher.ScrubField("hardware.board.biosVersion", "PF/2A model", Placeholder));
    }

    [Fact]
    public void Two_serials_with_the_same_letters_are_both_found_in_their_own_form()
    {
        foreach (var serials in new[] { new[] { "PF2A41XK9", "PF/ 2A#41XK9" }, ["PF/ 2A#41XK9", "PF2A41XK9"] })
        {
            var matcher = SerialMatcher.FromSerials(serials);
            foreach (var serial in serials)
            {
                Assert.Equal("x <redacted> y", matcher.ScrubField("hardware.board.biosVersion", "x " + serial + " y", Placeholder));
            }
        }
    }

    [Theory]
    [InlineData("ABCD-1234-EFGH", "abcd1234efgh")]
    [InlineData("ABCD1234EFGH", "ABCD-1234-EFGH")]
    [InlineData("AB CD 1234", "ab_cd_1234")]
    [InlineData("S6B0FAKE000001A", "s6b0fake000001a")]
    public void The_echo_ignores_case_and_the_separators_between_characters(string serial, string echo)
    {
        var node = Machine(serial, "ZZ", sku: "S", version: "V", product: echo, bios: "x " + echo + " y", partNumber: "N", wrapped: false);
        On.RedactJson(node);
        Assert.Equal(Placeholder, Field(node, "hardware.board.product", false));
        Assert.Equal("x <redacted> y", Field(node, "hardware.board.biosVersion", false));
    }

    [Fact]
    public void A_disks_unique_id_is_an_echo_source_without_its_type_prefix()
    {
        var node = JsonNode.Parse("""{"storage":[{"uniqueId":"eui.0025385b21fa0e01","model":"Samsung SSD 980 PRO","firmware":"0025385B21FA0E01x"}]}""")!;
        On.RedactJson(node);
        Assert.Equal(Placeholder, node["storage"]![0]!["uniqueId"]!.GetValue<string>());
        Assert.Equal("<redacted>x", node["storage"]![0]!["firmware"]!.GetValue<string>());
        Assert.Equal("Samsung SSD 980 PRO", node["storage"]![0]!["model"]!.GetValue<string>());
    }

    [Fact]
    public void The_echo_check_reaches_array_strings_and_not_only_named_fields()
    {
        var node = JsonNode.Parse("""{"list":["see ZQ7K2M4X9P here","plain"],"board":{"serialNumber":"ZQ7K2M4X9P"}}""")!;
        On.RedactJson(node);
        Assert.Equal("see <redacted> here", node["list"]![0]!.GetValue<string>());
        Assert.Equal("plain", node["list"]![1]!.GetValue<string>());
    }

    [Fact]
    public void A_tree_with_no_serial_has_nothing_to_echo_and_a_serial_in_one_tree_is_not_remembered_for_the_next()
    {
        var first = JsonNode.Parse("""{"board":{"serialNumber":"ZQ7K2M4X9P","skuNumber":"ZQ7K2M4X9P"}}""")!;
        On.RedactJson(first);
        Assert.Equal(Placeholder, first["board"]!["skuNumber"]!.GetValue<string>());

        // the redactor is shared by the whole process: what one report held must not hide a field of another
        var second = JsonNode.Parse("""{"board":{"product":"ZQ7K2M4X9P"}}""")!;
        On.RedactJson(second);
        Assert.Equal("ZQ7K2M4X9P", second["board"]!["product"]!.GetValue<string>());
    }

    [Fact]
    public void With_redaction_off_nothing_is_hidden_and_nothing_is_read()
    {
        var node = Machine("ZQ7K2M4X9P", "QQ-9X7K2M4P-0042", sku: "ZQ7K2M4X9P", version: "SN-9X7K2M4P-0042", product: "PF2ABCDE", bios: "ZQ7K2M4X9P", partNumber: "ZQ7K2M4X9P", wrapped: false);
        var before = node.ToJsonString();
        Off.RedactJson(node);
        Assert.Equal(before, node.ToJsonString());
    }

    // ---- what is not worth matching ------------------------------------------------------------------------------------

    public static TheoryData<string> JunkSerials() => new()
    {
        "SerNum0", "16843009", "12345678", "ABCDEF", "Default", "Unspecified", "Fill By OEM", "FILLBYOEM", "Fill By O.E.M.", "Not Provided",
        "Not Defined", "Undefined", "Standard", "Notebook", "Desktop", "Chassis Serial", "System Product Name", "INVALID SERIAL",
        "Samsung", "Kingston", "Microsoft", "Generic", "Lenovo", "Corsair",
    };

    [Theory]
    [MemberData(nameof(JunkSerials))]
    public void A_placeholder_serial_or_a_maker_name_does_not_break_a_good_field(string serial)
    {
        const string Text = "Default string Samsung SSD 990 PRO Kingston Microsoft Generic Standard Notebook Desktop Unspecified ABCDEF SerNum0 16843009 12345678 Fill By OEM Not Provided Not Defined Undefined Chassis Serial System Product Name INVALID SERIAL Lenovo Corsair";
        var node = Machine(
            systemSerial: serial, memorySerial: serial, sku: Text, version: Text, product: Text, bios: Text, partNumber: Text, wrapped: false);
        On.RedactJson(node);

        Assert.Equal(Text, Field(node, "hardware.board.product", false));
        Assert.Equal(Text, Field(node, "hardware.board.biosVersion", false));
        Assert.Equal(Text, Field(node, "hardware.board.details.system.version", false));
        Assert.Equal(Text, Field(node, "hardware.memory.modules[].partNumber", false));
    }

    [Theory]
    [InlineData("Default", "Default string")]
    [InlineData("Samsung", "Samsung SSD 990 PRO")]
    [InlineData("Unspecified", "Unspecified")]
    public void A_serial_of_letters_only_is_never_an_echo_source(string serial, string field)
    {
        var node = Machine(serial, serial, sku: "S", version: "V", product: field, bios: field, partNumber: field, wrapped: false);
        On.RedactJson(node);
        Assert.Equal(field, Field(node, "hardware.board.product", false));
        Assert.Equal(field, Field(node, "hardware.memory.modules[].partNumber", false));
    }

    [Fact]
    public void A_letters_only_serial_has_no_core_and_one_with_a_digit_has()
    {
        Assert.Null(SerialMatcher.Core("ZQKMXPWRTV"));
        Assert.Null(SerialMatcher.Core("ZQK-MXP-WRTV"));
        Assert.Equal("ZQ7KMXPWRTV", SerialMatcher.Core("ZQ7-KMXP-WRTV"));
        Assert.Equal("5CD1234XYZ", SerialMatcher.Core("5CD1234XYZ"));
        Assert.Equal("0025385b21fa0e01", SerialMatcher.Core("eui.0025385b21fa0e01"));
        Assert.Equal("1234567890A", SerialMatcher.Core("1234567890A"));
    }

    // ---- a serial of letters only, when it is the whole value of one of five fields ------------------------------------------

    [Theory]
    [InlineData("hardware.board.product", "ZQKMXPWRTV")]
    [InlineData("hardware.board.product", "zqkmxpwrtv")]
    [InlineData("hardware.board.product", "ZQK-MXP-WRTV")]
    [InlineData("hardware.board.product", "ZQK MXPWRTV")]
    [InlineData("hardware.board.product", "zqk_mxp.wrtv")]
    [InlineData("hardware.board.details.system.skuNumber", "ZQKMXPWRTV")]
    [InlineData("hardware.board.details.system.version", "ZQKMXPWRTV")]
    [InlineData("hardware.board.details.system.family", "ZQKMXPWRTV")]
    [InlineData("hardware.board.details.chassis.version", "ZQKMXPWRTV")]
    public void A_serial_of_letters_only_is_hidden_when_it_is_the_whole_value_of_one_of_the_five_fields(string path, string value)
    {
        foreach (var wrapped in new[] { false, true })
        {
            var node = Build(path, value, wrapped);
            node["hardware"]!["board"]!["serialNumber"] = JsonValue.Create("ZQKMXPWRTV");
            On.RedactJson(node);
            Assert.Equal(Placeholder, Read(node, path, wrapped));
        }
    }

    [Theory]
    [InlineData("hardware.board.product", "Board ZQKMXPWRTV")] // a part of the value: only the echo of a serial with a digit cuts into a value
    [InlineData("hardware.board.product", "ZQKMXPWRTV-2")]
    [InlineData("hardware.board.biosVersion", "ZQKMXPWRTV")] // not one of the five fields
    [InlineData("hardware.board.revision", "ZQKMXPWRTV")]
    [InlineData("hardware.memory.modules[].partNumber", "ZQKMXPWRTV")]
    [InlineData("hardware.board.details.system.product", "ZQKMXPWRTV")]
    [InlineData("hardware.gpus[].name", "ZQKMXPWRTV")]
    public void A_serial_of_letters_only_stays_where_it_is_a_part_of_the_value_or_in_another_field(string path, string value)
    {
        foreach (var wrapped in new[] { false, true })
        {
            var node = Build(path, value, wrapped);
            node["hardware"]!["board"] ??= new JsonObject();
            node["hardware"]!["board"]!["serialNumber"] = JsonValue.Create("ZQKMXPWRTV");
            On.RedactJson(node);
            Assert.Equal(value, Read(node, path, wrapped));
        }
    }

    [Theory]
    [MemberData(nameof(JunkSerials))]
    [InlineData("ABCDE")] // shorter than 6
    [InlineData("AAAAAAAA")] // one repeated character
    public void A_placeholder_or_a_maker_name_that_is_a_whole_value_stays(string serial)
    {
        foreach (var path in new[] { "hardware.board.product", "hardware.board.details.system.skuNumber", "hardware.board.details.chassis.version" })
        {
            var node = Build(path, serial, wrapped: false);
            node["hardware"]!["board"]!["serialNumber"] = JsonValue.Create(serial);
            On.RedactJson(node);
            Assert.Equal(serial, Read(node, path, wrapped: false));
        }
    }

    [Fact]
    public void A_serial_of_letters_only_is_not_hidden_whole_when_redaction_is_off_or_when_the_report_has_none()
    {
        var node = Build("hardware.board.product", "ZQKMXPWRTV", wrapped: true);
        node["hardware"]!["board"]!["serialNumber"] = JsonValue.Create("ZQKMXPWRTV");
        Off.RedactJson(node);
        Assert.Equal("ZQKMXPWRTV", Read(node, "hardware.board.product", wrapped: true));

        var other = Build("hardware.board.product", "ZQKMXPWRTV", wrapped: true);
        On.RedactJson(other);
        Assert.Equal("ZQKMXPWRTV", Read(other, "hardware.board.product", wrapped: true));
    }

    [Fact]
    public void The_whole_value_fields_are_the_five_and_the_matcher_answers_only_for_a_serial_of_letters_only()
    {
        Assert.Equal(
            ["board.product", "details.chassis.version", "details.system.family", "details.system.skuNumber", "details.system.version"],
            SimpleRedactor.WholeValuePaths.Order().ToArray());

        var matcher = SerialMatcher.FromSerials(["ZQKMXPWRTV", "ZQ7KMXPWRTV", "Samsung"]);
        Assert.True(matcher.IsWholeValue("zqk-mxp-wrtv"));
        Assert.False(matcher.IsWholeValue("ZQ7KMXPWRTV")); // a serial with a digit is the echo's: not a whole-value one
        Assert.False(matcher.IsWholeValue("Samsung"));
        Assert.False(matcher.IsWholeValue("Board ZQKMXPWRTV"));
        Assert.False(matcher.IsWholeValue(""));
        Assert.False(SerialMatcher.Empty.IsWholeValue("ZQKMXPWRTV"));
    }

    [Fact]
    public void A_matcher_with_only_letters_only_serials_is_not_empty_and_one_with_nothing_is()
    {
        Assert.True(SerialMatcher.Empty.IsEmpty);
        Assert.True(SerialMatcher.FromSerials(["Samsung", "ABCDE", "Default string"]).IsEmpty);
        Assert.False(SerialMatcher.FromSerials(["ZQKMXPWRTV"]).IsEmpty); // the whole-value set alone is something to hide
        Assert.False(SerialMatcher.FromSerials(["ZQ7KMXPWRTV"]).IsEmpty);
    }

    [Fact]
    public void ScrubField_is_the_one_entry_all_routes_use_and_gives_the_same_answer_as_the_redactor_walk()
    {
        var matcher = SerialMatcher.FromSerials(["ZQKMXPWRTV", "ZQ7KMXPWRTV"]);
        // whole value: only the five paths, only when the whole text is a letters-only serial
        Assert.Equal(Placeholder, matcher.ScrubField("hardware.board.product", "zqk-mxp-wrtv", Placeholder));
        Assert.Equal(Placeholder, matcher.ScrubField("board.product", "ZQKMXPWRTV", Placeholder));
        Assert.Equal(Placeholder, matcher.ScrubField("hardware.board.details.chassis.version", "ZQKMXPWRTV", Placeholder));
        Assert.Equal("ZQKMXPWRTV", matcher.ScrubField("hardware.board.biosVersion", "ZQKMXPWRTV", Placeholder));
        Assert.Equal("Board ZQKMXPWRTV", matcher.ScrubField("board.product", "Board ZQKMXPWRTV", Placeholder));
        // echo: anywhere
        Assert.Equal("Board " + Placeholder, matcher.ScrubField("board.product", "Board ZQ7KMXPWRTV", Placeholder));
        Assert.Equal("PN-" + Placeholder + "-A", matcher.ScrubField("memory.partNumber", "PN-ZQ7KMXPWRTV-A", Placeholder));
        // shape: the four fields, with no serial to compare with
        Assert.Equal(Placeholder, SerialMatcher.Empty.ScrubField("hardware.board.details.system.skuNumber", "PF2ABCDE", Placeholder));
        Assert.Equal("PF2ABCDE", SerialMatcher.Empty.ScrubField("hardware.board.biosVersion", "PF2ABCDE", Placeholder));
        // the whole-value rule asks the original text, the rest the cleaned one
        Assert.Equal(Placeholder, matcher.ScrubField("board.product", "ZQKMXPWRTV", "cleaned", Placeholder));
        Assert.Equal("cleaned", matcher.ScrubField("board.product", "something else", "cleaned", Placeholder));
        Assert.True(matcher.IsWholeValueAt("board.product", "ZQKMXPWRTV"));
        Assert.False(matcher.IsWholeValueAt("board.revision", "ZQKMXPWRTV"));
    }

    // ---- a match that takes too long hides the whole text ----------------------------------------------------------------

    [Fact]
    public void A_match_that_times_out_hides_the_whole_text()
    {
        var tree = JsonNode.Parse("""{"board":{"serialNumber":"ZQ7KMXPWRTV"}}""")!;
        var matcher = SerialMatcher.FromTree(tree, TimeSpan.FromTicks(1));
        var text = string.Concat(Enumerable.Repeat("ZQ7KMXPWRT ", 400_000)) + "tail ZQ7KMXPWRTV";

        Assert.Equal(Placeholder, matcher.Apply(text, Placeholder));
    }

    [Fact]
    public void A_json_string_that_times_out_is_hidden_whole_and_the_short_ones_stay()
    {
        var tree = JsonNode.Parse("""{"board":{"serialNumber":"ZQ7KMXPWRTV"}}""")!;
        var matcher = SerialMatcher.FromTree(tree, TimeSpan.FromTicks(1));
        var node = new JsonObject
        {
            ["long"] = string.Concat(Enumerable.Repeat("ZQ7KMXPWRT ", 400_000)),
            ["short"] = "plain",
        };

        matcher.ScrubStrings(node, Placeholder);

        Assert.Equal(Placeholder, node["long"]!.GetValue<string>());
        Assert.Equal("plain", node["short"]!.GetValue<string>());
    }

    [Fact]
    public void ScrubStrings_replaces_the_copy_in_objects_and_arrays_and_keeps_the_rest()
    {
        var matcher = SerialMatcher.FromSerials(["ZQ7KMXPWRTV"]);
        var node = JsonNode.Parse("""{"a":"Board ZQ7-KMXP-WRTV","b":["x zq7kmxpwrtv y",{"c":"ZQ7KMXPWRTV"}],"d":5,"e":null,"ZQ7KMXPWRTV":"keep the name"}""")!;

        matcher.ScrubStrings(node, Placeholder);

        Assert.Equal("Board <redacted>", node["a"]!.GetValue<string>());
        Assert.Equal("x <redacted> y", node["b"]![0]!.GetValue<string>());
        Assert.Equal(Placeholder, node["b"]![1]!["c"]!.GetValue<string>());
        Assert.Equal(5, node["d"]!.GetValue<int>());
        Assert.Equal("keep the name", node["ZQ7KMXPWRTV"]!.GetValue<string>());
    }

    // ---- the shape check ---------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> ShapedFields()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var path in new[] { "board.details.system.skuNumber", "board.details.system.version", "board.details.system.family", "board.details.chassis.version" })
        {
            // serial-like: hidden (the 4 synthetic values the 0.7.8 check found, then the other spellings the rule is meant for)
            foreach (var serial in new[] { "PF2ABCDE", "5CD1234XYZ", "C02XK1ABJG5H", "SN-9X7K2M4P-0042", "1234567890", "AB12-CD34-EF56", "pf2abcde" })
            {
                data.Add(path, serial, Placeholder);
            }

            // a serial inside a sentence: only that word goes
            data.Add(path, "Lenovo PF2ABCDE", "Lenovo " + Placeholder);
            data.Add(path, "SN: C02XK1ABJG5H (rev A)", "SN: " + Placeholder + " (rev A)");
            data.Add(path, "(PF2ABCDE)", "(" + Placeholder + ")");
            data.Add(path, "SN=PF2ABCDE", "SN=" + Placeholder); // "=" ends a word like ":" does
            data.Add(path, "serial=C02XK1ABJG5H;rev=A", "serial=" + Placeholder + ";rev=A");

            // a model name: kept
            foreach (var model in new[]
            {
                "ThinkCentre M920q", "Z840", "Z840 Workstation", "Surface_Laptop_4_1950", "8TJ88EA#ABJ", "4WN72AV", "To Be Filled By O.E.M.", "Default string",
                "Not Specified", "System Version", "1.0", "V1.2.3", "A13", "Rev 1.02", "ASUS-NotebookSKU", "LENOVO_MT_21HD_BU_Think_FM_ThinkCentre M920q",
                "Aspire A315-23", "SF314-58", "J72739-304", "PRIME B550-PLUS", "TUF GAMING B550-PLUS (WI-FI)", "20240101", "ThinkPad X1 Carbon Gen 9",
                "G513QR-HN001", "OptiPlex 7090", "Precision 3660 Tower", "103C_5336AN HP ProBook", "ZZ-OWNER-NAME-QQ", string.Empty,
            })
            {
                data.Add(path, model, model);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ShapedFields))]
    public void A_serial_shaped_word_in_a_model_field_is_hidden_and_a_model_name_stays(string path, string input, string expected)
    {
        foreach (var wrapped in new[] { false, true })
        {
            foreach (var root in new[] { "hardware.", string.Empty })
            {
                var node = Build(root + path, input, wrapped);
                On.RedactJson(node);
                Assert.Equal(expected, Read(node, root + path, wrapped));
            }
        }
    }

    [Theory]
    // fields that hold long words of letters and digits by nature: the shape rule does not look at them
    [InlineData("board.product", "21HD00FJJP")]
    [InlineData("board.product", "PRIME B550-PLUS")]
    [InlineData("board.product", "ThinkCentre M920q")]
    [InlineData("board.biosVersion", "F13")]
    [InlineData("board.biosVersion", "2.4.0")]
    [InlineData("board.biosVersion", "ASUS 3801")]
    [InlineData("board.biosVersion", "N3HET84W (1.84 )")]
    [InlineData("board.revision", "PF2ABCDE")]
    [InlineData("memory.modules[].partNumber", "M378A1K43DB2-CTD")]
    [InlineData("memory.modules[].partNumber", "CT16G4DFRA32A.M16FP")]
    [InlineData("memory.modules[].partNumber", "SN-9X7K2M4P-0042")]
    [InlineData("board.details.system.product", "21HD00FJJP")]
    [InlineData("board.details.chassis.manufacturer", "PF2ABCDE")]
    [InlineData("gpus[].name", "PF2ABCDE")]
    [InlineData("storage[].firmware", "5B2QGXA7")]
    [InlineData("os.details.displayVersion", "23H2")]
    public void The_shape_rule_does_not_touch_fields_that_are_long_words_of_letters_and_digits_by_nature(string path, string input)
    {
        foreach (var wrapped in new[] { false, true })
        {
            var node = Build("hardware." + path, input, wrapped);
            On.RedactJson(node);
            Assert.Equal(input, Read(node, "hardware." + path, wrapped));
        }
    }

    [Fact]
    public void The_shaped_paths_are_listed_in_one_place_and_the_shape_rule_stops_at_them()
    {
        Assert.Equal(
            ["details.chassis.version", "details.system.family", "details.system.skuNumber", "details.system.version"],
            SimpleRedactor.SerialShapedPaths.Order().ToArray());
        Assert.True(SimpleRedactor.IsSerialShapedPath("hardware.board.details.system.skuNumber"));
        Assert.True(SimpleRedactor.IsSerialShapedPath("board.details.chassis.version"));
        Assert.False(SimpleRedactor.IsSerialShapedPath("hardware.os.version"));
        Assert.False(SimpleRedactor.IsSerialShapedPath("hardware.board.details.system.product"));
        Assert.False(SimpleRedactor.IsSerialShapedPath("hardware.board.biosVersion"));
        Assert.False(SimpleRedactor.IsSerialShapedPath("hardware.memory.modules[].partNumber"));
        Assert.False(SimpleRedactor.IsSerialShapedPath("mydetails.system.skuNumber"));
    }

    [Fact]
    public void With_redaction_off_the_shape_rule_changes_nothing()
    {
        var node = Build("hardware.board.details.system.skuNumber", "PF2ABCDE", wrapped: true);
        Off.RedactJson(node);
        Assert.Equal("PF2ABCDE", Read(node, "hardware.board.details.system.skuNumber", wrapped: true));
    }

    [Theory]
    [InlineData("PF2ABCDE", true)]
    [InlineData("5CD1234XYZ", true)]
    [InlineData("C02XK1ABJG5H", true)]
    [InlineData("SN-9X7K2M4P-0042", true)]
    [InlineData("1234567890", true)]
    [InlineData("123-456-7890", true)]
    [InlineData("AB12-CD34-EF56", true)]
    [InlineData("PF2ABCD", false)] // 7 characters
    [InlineData("ABCDEFGH", false)] // no digit
    [InlineData("12345678", false)] // a date, a short number
    [InlineData("B550-PLUS", false)]
    [InlineData("SF314-58", false)]
    [InlineData("J72739-304", false)]
    [InlineData("AB12-CD34", false)] // one hyphen, no group of 8
    [InlineData("8TJ88EA#ABJ", false)]
    [InlineData("Surface_Laptop_4_1950", false)]
    [InlineData("1.0.0.12", false)]
    [InlineData("-PF2ABCDE", false)]
    [InlineData("PF2ABCDE-", false)]
    [InlineData("", false)]
    public void LooksLikeSerial_is_conservative(string word, bool expected) => Assert.Equal(expected, SerialMatcher.LooksLikeSerial(word));

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static JsonNode Build(string path, string text, bool wrapped)
    {
        var segments = path.Split('.');
        JsonNode child = wrapped ? new JsonObject { ["value"] = text, ["status"] = "ok", ["source"] = "test" } : JsonValue.Create(text)!;
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            var isList = segments[i].EndsWith("[]", StringComparison.Ordinal);
            var name = isList ? segments[i][..^2] : segments[i];
            child = new JsonObject { [name] = isList ? new JsonArray(child) : child };
        }

        return child;
    }

    private static string Read(JsonNode node, string path, bool wrapped)
    {
        foreach (var segment in path.Split('.'))
        {
            node = segment.EndsWith("[]", StringComparison.Ordinal) ? node[segment[..^2]]![0]! : node[segment]!;
        }

        return wrapped ? node["value"]!.GetValue<string>() : node.GetValue<string>();
    }
}

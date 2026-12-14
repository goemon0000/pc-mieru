using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The detail grid of "PC configuration" names a row after its JSON key. A key with no entry in the string table was shown as the key itself
/// cut into words ("Bios Rom Size Bytes", "Pcie Max Generation"), in Japanese too. Every key the model can hold must have a label in both languages.
/// </summary>
public class HardwareKeyLabelTests
{
    private const string ModelNamespace = "PcMieru.Core.Hardware.Model";

    /// <summary>
    /// Every key that can be a row of the grid, found from the types of the model: a leaf is any property that is not itself a record of the model
    /// (a record is opened into its members, a list of records becomes child parts whose members are rows).
    /// </summary>
    private static SortedSet<string> ModelLeafKeys()
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Type>();
        foreach (var category in typeof(HardwareInfo).GetProperties().Where(p => p.Name is not ("SchemaVersion" or "CollectedAtUtc")))
        {
            Walk(Element(category.PropertyType), keys, seen);
        }

        return keys;
    }

    private static void Walk(Type record, SortedSet<string> keys, HashSet<Type> seen)
    {
        if (!seen.Add(record))
        {
            return;
        }

        foreach (var property in record.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var type = Element(property.PropertyType);
            if (type.IsClass && type.Namespace == ModelNamespace)
            {
                Walk(type, keys, seen);
            }
            else
            {
                keys.Add(JsonNamingPolicy.CamelCase.ConvertName(property.Name));
            }
        }
    }

    /// <summary>The type a property finally holds: Value&lt;T&gt; and a list are looked through (a list of strings stays a list: it is one row).</summary>
    private static Type Element(Type type)
    {
        while (true)
        {
            if (Nullable.GetUnderlyingType(type) is { } inner)
            {
                type = inner;
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition().Name == "Value`1")
            {
                type = type.GetGenericArguments()[0];
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                && type.GetGenericArguments()[0] is { IsClass: true, Namespace: ModelNamespace } record)
            {
                return record;
            }
            else
            {
                return type;
            }
        }
    }

    private static bool IsInstructionName(string key) =>
        key.Length > 0 && char.IsAsciiLetterUpper(key[0]) && key.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '.' or '-');

    private static HashSet<string> StaticLabelKeys() => StaticHardwareStrings.CreateEntries()
        .Where(e => e.Key.StartsWith("gui.hw.f.", StringComparison.Ordinal))
        .Select(e => e.Key["gui.hw.f.".Length..])
        .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Every_key_the_model_can_hold_has_a_label_in_the_string_table()
    {
        var table = PartsModel.LabelKeys.Concat(StaticLabelKeys()).ToHashSet(StringComparer.Ordinal);
        var keys = ModelLeafKeys();
        Assert.True(keys.Count > 100, "the walk of the model found only " + keys.Count + " keys");
        var missing = keys.Where(k => !table.Contains(k)).Select(k => k + " (shown as \"" + PartsModel.Humanize(k) + "\")").ToArray();

        Assert.True(missing.Length == 0, "keys with no label, shown as their own name in every language:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Every_listed_label_key_has_both_a_Japanese_and_an_English_text()
    {
        var entries = HardwareStrings.All.ToDictionary(e => e.Key, StringComparer.Ordinal);
        foreach (var key in HardwareStrings.FieldKeys)
        {
            Assert.True(entries.TryGetValue("gui.hw.f." + key, out var entry), "FieldKeys lists " + key + " but the table has no gui.hw.f." + key);
            Assert.False(string.IsNullOrWhiteSpace(entry.Ja), key + " has no Japanese text");
            Assert.False(string.IsNullOrWhiteSpace(entry.En), key + " has no English text");
        }

        // A label in the table that FieldKeys does not list is never used: PartsModel.LabelKeys is built from FieldKeys.
        var unlisted = entries.Keys.Where(k => k.StartsWith("gui.hw.f.", StringComparison.Ordinal))
            .Select(k => k["gui.hw.f.".Length..]).Except(HardwareStrings.FieldKeys).ToArray();
        Assert.True(unlisted.Length == 0, "labels in the table that FieldKeys does not list (never shown): " + string.Join(", ", unlisted));
    }

    [Fact]
    public async Task Every_field_of_the_static_part_details_has_a_label()
    {
        var table = PartsModel.LabelKeys.Concat(StaticLabelKeys()).ToHashSet(StringComparer.Ordinal);
        var session = FakeStaticParts.CreateSession();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var category in new[] { HardwareCategory.Cpu, HardwareCategory.Memory, HardwareCategory.Board })
        {
            var details = await session.GetAsync(category);
            foreach (var field in details.Fields.Concat(details.Sections.SelectMany(s => s.Fields)))
            {
                var marker = field.Key.IndexOf(" #", StringComparison.Ordinal);
                var key = marker < 0 ? field.Key : field.Key[..marker];
                if (!table.Contains(key) && !IsInstructionName(key))
                {
                    missing.Add(category + ": " + key);
                }
            }
        }

        Assert.True(missing.Count == 0, "static fields with no label:\n" + string.Join("\n", missing));
    }

    /// <summary>
    /// A JSON model with every key the model has: each leaf present (status ok), each list of records with one item. Built from the types, so a
    /// key added to the model later is in it without anyone remembering to add it to the test.
    /// </summary>
    private static JsonObject FullModel()
    {
        var root = new JsonObject();
        foreach (var category in typeof(HardwareInfo).GetProperties().Where(p => p.Name is not ("SchemaVersion" or "CollectedAtUtc")))
        {
            root[JsonNamingPolicy.CamelCase.ConvertName(category.Name)] = Property(category.PropertyType);
        }

        return root;
    }

    private static JsonNode? Property(Type type)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition().Name == "Value`1")
        {
            return new JsonObject { ["status"] = "ok", ["source"] = "test", ["value"] = Sample(type.GetGenericArguments()[0]) };
        }

        return Sample(type);
    }

    private static JsonNode? Sample(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var element = type.GetGenericArguments()[0];
            return new JsonArray(Sample(element));
        }

        if (type.IsClass && type.Namespace == ModelNamespace)
        {
            var obj = new JsonObject();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                obj[JsonNamingPolicy.CamelCase.ConvertName(property.Name)] = Property(property.PropertyType);
            }

            return obj;
        }

        if (type.IsEnum)
        {
            return JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName(Enum.GetNames(type)[0]));
        }

        return Type.GetTypeCode(type) switch
        {
            TypeCode.String => JsonValue.Create("x"),
            TypeCode.Boolean => JsonValue.Create(true),
            TypeCode.Double or TypeCode.Single or TypeCode.Decimal => JsonValue.Create(1.5),
            TypeCode.Object => JsonValue.Create("x"),
            _ => JsonValue.Create(1),
        };
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public async Task No_row_of_any_part_is_named_by_its_cut_up_key(Language language)
    {
        using var locale = Harness.Locale(language);
        var (nodes, strings) = await ModelWithStaticDetails();

        var table = PartsModel.LabelKeys.Concat(StaticLabelKeys()).ToHashSet(StringComparer.Ordinal);
        var rowsSeen = 0;
        var raw = new SortedSet<string>(StringComparer.Ordinal);
        void Check(PartsNode node)
        {
            foreach (var labels in new StaticHardwareStrings?[] { null, strings })
            {
                foreach (var row in PartsModel.Rows(node, labels))
                {
                    rowsSeen++;
                    var key = row.Key.Split(' ', 2)[0];
                    if (!key.StartsWith('#') && row.Label == PartsModel.Humanize(key) && !table.Contains(key) && !IsInstructionName(key))
                    {
                        raw.Add(node.CategoryKey + ": " + key + " -> \"" + row.Label + "\"");
                    }
                }
            }

            foreach (var child in node.Children)
            {
                Check(child);
            }
        }

        foreach (var node in nodes)
        {
            Check(node);
        }

        Assert.True(rowsSeen > 200, "only " + rowsSeen + " rows were looked at");
        Assert.True(raw.Count == 0, "rows named by their cut-up key (" + language + "):" + Environment.NewLine + string.Join(Environment.NewLine, raw));
    }

    /// <summary>
    /// The label without what is in brackets. A row whose label is the bare words while another says the same words with a bracket ("Maximum
    /// clock" beside "Maximum clock (SMBIOS)") cannot be told from it; two that each carry their own bracket ("(CPUID)", "(SMBIOS)") can.
    /// </summary>
    private static string Bare(string label) =>
        System.Text.RegularExpressions.Regex.Replace(label, @"\s*[（(][^）)]*[）)]", string.Empty).Trim();

    private static async Task<(List<PartsNode> Nodes, StaticHardwareStrings Strings)> ModelWithStaticDetails()
    {
        var nodes = PartsModel.Build(FullModel());
        var strings = new StaticHardwareStrings();
        var session = FakeStaticParts.CreateSession();
        foreach (var (id, category) in new[] { ("cpu", HardwareCategory.Cpu), ("memory", HardwareCategory.Memory), ("board", HardwareCategory.Board) })
        {
            PartsModel.ApplyStaticDetails(PartsModel.Find(nodes, id)!, await session.GetAsync(category), strings);
        }

        return (nodes, strings);
    }

    /// <summary>Two rows of one part with the same words in front of them cannot be told apart (the CPU had "Maximum clock" twice).</summary>
    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public async Task No_two_rows_of_one_part_carry_the_same_label(Language language)
    {
        using var locale = Harness.Locale(language);
        var (nodes, strings) = await ModelWithStaticDetails();
        var same = new SortedSet<string>(StringComparer.Ordinal);
        void Check(PartsNode node)
        {
            // The board's system and chassis records repeat the names of the board's own fields (Manufacturer, Serial number ...): a separate matter.
            var rows = node.Id == "board" ? [] : PartsModel.Rows(node, strings).Where(r => !r.Key.StartsWith('#')).ToArray();
            foreach (var group in rows.GroupBy(r => Bare(r.Label)).Where(g => g.Count() > 1 && g.Any(r => r.Label == g.Key)))
            {
                same.Add(node.Id + ": \"" + group.Key + "\" <- " + string.Join(", ", group.Select(r => r.Key + " [" + r.Label + "]")));
            }

            foreach (var child in node.Children)
            {
                Check(child);
            }
        }

        foreach (var node in nodes)
        {
            Check(node);
        }

        Assert.True(same.Count == 0, "rows with the same label (" + language + "):" + Environment.NewLine + string.Join(Environment.NewLine, same));
    }

    /// <summary>
    /// A machine with two packages (two Type 4 records): the SMBIOS maximum clock cannot be tied to one socket, so its static row is "unsupported" and
    /// does not replace the dynamic one; the dynamic row stays beside the CPUID one. The dynamic row says where its number comes from, so no two rows
    /// of the CPU read the same.
    /// </summary>
    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public async Task A_machine_with_two_packages_has_no_two_cpu_rows_with_the_same_label(Language language)
    {
        using var locale = Harness.Locale(language);
        var nodes = PartsModel.Build(FullModel());
        var strings = new StaticHardwareStrings();
        var single = await FakeStaticParts.CreateSession().GetAsync(HardwareCategory.Cpu);
        var fields = single.Fields.Select(f => f.Key switch
        {
            "smbiosMaxMhz" => f with { Value = Value.Unsupported<StaticPartData>("firmware:SMBIOS", "no unambiguous Type 4 socket mapping") },
            "packageCount" => f with { Value = Value.Ok(new StaticPartData(Int32: 2), "topology") },
            _ => f,
        }).ToArray();
        var cpu = PartsModel.Find(nodes, "cpu")!;
        PartsModel.ApplyStaticDetails(cpu, new StaticPartDetails(fields, []), strings);

        var rows = PartsModel.Rows(cpu, strings);

        Assert.Contains(rows, r => r.Key == "maxClockMhz");
        Assert.DoesNotContain(rows, r => r.Key == "smbiosMaxMhz");
        var clocks = rows.Where(r => r.Key is "maxClockMhz" or "cpuidMaxMhz" or "smbiosMaxMhz").Select(r => r.Label).ToArray();
        Assert.Equal(clocks.Length, clocks.Distinct().Count());
        Assert.DoesNotContain(rows.GroupBy(r => Bare(r.Label)), g => g.Count() > 1 && g.Any(r => r.Label == g.Key));
    }
}

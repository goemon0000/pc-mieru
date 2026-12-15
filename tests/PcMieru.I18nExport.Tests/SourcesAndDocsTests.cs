using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PcMieru.Core;

namespace PcMieru.I18nExport.Tests;

internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PcMieru.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("PcMieru.slnx was not found above " + AppContext.BaseDirectory);
    }

    public static string DocsFile(string name) => Path.Combine(Root, "docs", "i18n", name);

    public static string AssemblyNameOf(string csproj) =>
        XDocument.Load(csproj).Descendants("AssemblyName").FirstOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(csproj);
}

public class SourcesTests
{
    [Fact]
    public void Every_project_that_holds_a_string_table_is_known_to_the_tool()
    {
        var tool = File.ReadAllText(Path.Combine(Repo.Root, "tools", "i18n-export", "I18nExport.csproj"));
        var found = 0;
        foreach (var csproj in Directory.GetFiles(Path.Combine(Repo.Root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var folder = Path.GetDirectoryName(csproj)!;
            var holdsTable = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .Any(f => File.ReadAllText(f).Contains("StringEntry", StringComparison.Ordinal));
            if (!holdsTable)
            {
                continue;
            }

            found++;
            var name = Repo.AssemblyNameOf(csproj);
            Assert.Contains(name, SourceCatalog.AssemblyNames);
            Assert.Contains(Path.GetFileName(csproj), tool);
        }

        Assert.True(found >= 4, "found only " + found + " projects with a string table");
    }

    [Fact]
    public void The_tool_finds_the_keys_of_every_assembly_and_not_twice()
    {
        var real = SourceCatalog.Discover();
        var keys = real.Entries.Select(e => e.Key).ToArray();
        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.Empty(real.Problems);
        Assert.Contains("core.lang.notavailable", keys);
        Assert.Contains("cli.perf.top", keys);                    // a command's own Texts
        Assert.Contains("gui.proc.confirm.tree.ok", keys);         // the window
        Assert.Contains(keys, k => k.StartsWith("report.", StringComparison.Ordinal));
        Assert.Contains(keys, k => k.StartsWith("mgmt.", StringComparison.Ordinal));
    }

    [Fact]
    public void Plural_forms_of_the_real_table_are_exported_with_the_rule_the_app_uses()
    {
        // Whatever plural groups the real table has (none yet in 0.8.0), each has an "other" or a plain English to fall back on.
        var real = SourceCatalog.Discover();
        foreach (var group in real.Groups)
        {
            Assert.True(real.IsRegistered(group + "#other") || real.IsRegistered(group), group);
        }
    }
}

public class DocsTests
{
    private static readonly string[] Tags = ["zh-Hans", "zh-Hant", "ko", "es", "pt-BR", "de", "fr", "ru"];

    [Fact]
    public void The_plural_table_of_the_docs_is_the_one_the_tool_uses()
    {
        var rows = File.ReadAllLines(Repo.DocsFile("PLURALS.md"), Encoding.UTF8)
            .Where(l => l.StartsWith("| ", StringComparison.Ordinal))
            .Select(l => l.Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .Where(c => c.Length >= 3 && Tags.Contains(c[0]))
            .ToDictionary(c => c[0], c => c);
        Assert.Equal(Tags.Order(StringComparer.Ordinal), rows.Keys.Order(StringComparer.Ordinal));

        foreach (var tag in Tags)
        {
            Assert.True(LanguageTags.TryParse(tag, out var language));
            string[] Names(string cell) => cell is "-" or "" ? [] : cell.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(PluralPlan.Required(language).Select(PluralPlan.Name), Names(rows[tag][1]));
            Assert.Equal(PluralPlan.Used(language).Select(PluralPlan.Name).Except(Names(rows[tag][1])).Order(), Names(rows[tag][2]).Order());
        }
    }

    [Fact]
    public void The_glossary_keeps_the_words_that_are_not_translated()
    {
        var glossary = File.ReadAllText(Repo.DocsFile("GLOSSARY.md"), Encoding.UTF8);
        foreach (var word in new[] { "PCミエル", "PC Mieru", "MCP", "SMBIOS", "WHEA", "GPU", "VRAM", "CPU", "RAM" })
        {
            Assert.Contains(word, glossary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_instructions_are_written_in_japanese_then_english_and_say_what_must_not_change()
    {
        var text = File.ReadAllText(Repo.DocsFile("INSTRUCTIONS.md"), Encoding.UTF8);
        Assert.Contains("{count}", text, StringComparison.Ordinal);
        Assert.Contains("{n}", text, StringComparison.Ordinal);
        Assert.Contains("CLDR", text, StringComparison.Ordinal);
        Assert.Contains("PLURALS.md", text, StringComparison.Ordinal);
        Assert.Contains("GLOSSARY.md", text, StringComparison.Ordinal);
        var japanese = text.IndexOf("日本語", StringComparison.Ordinal);
        var english = Regex.Match(text, "^# .*English", RegexOptions.Multiline).Index;
        Assert.True(japanese >= 0 && english > japanese, "the Japanese part must come first, the English part after it");
    }

    [Fact]
    public void The_shipped_files_are_in_the_canonical_form_the_tool_writes()
    {
        var folder = I18nCli.Locate()!;
        Assert.NotNull(folder);
        foreach (var tag in Tags)
        {
            var bytes = File.ReadAllBytes(Path.Combine(folder, tag + ".json"));
            var file = TranslationFile.Parse(bytes);
            Assert.Empty(file.Problems);
            var again = TranslationFile.Render(tag, file.SrcVersion, file.Entries.Select(e => KeyValuePair.Create(e.Key, (e.Text!, e.Source!))));
            Assert.Equal(Encoding.UTF8.GetString(bytes), again);
        }
    }
}

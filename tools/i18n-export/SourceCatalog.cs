using System.Reflection;
using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>What a key of a translation file is: a registered text, a plural form of one (<c>key#few</c>), or nothing the English table knows.</summary>
public enum KeyKind
{
    Plain,
    Form,
    Orphan,
}

/// <summary>
/// One thing a translator writes: <paramref name="Key"/> (a plain key, or <c>group#category</c>), the English and Japanese it is made from, and where that English comes from
/// (<paramref name="Origin"/>: "own" = the key's own text, "other" = the English of <c>group#other</c> because this form has none of its own, "plain" = the English of the plain key).
/// </summary>
public readonly record struct Slot(string Key, string? Group, PluralCategory? Category, string English, string Japanese, string Origin);

/// <summary>
/// The English table as the translation tooling sees it: every <see cref="StringEntry"/> of the shipped assemblies (or a list a test gives), and the questions a translation file needs
/// answered about it. The English of a key (and so its hash) is <see cref="Strings.EnglishOfForm"/> and the rules for what a translation may contain are
/// <see cref="TranslationOverlay.Check"/>: the very functions the app uses, so a file this tool accepts is a file the app shows.
/// </summary>
public sealed class SourceCatalog
{
    /// <summary>
    /// Keys no translation is written for. <c>core.lang.notavailable</c> is the refusal of a <c>--lang</c> that is not shipped yet; it is made before any language is chosen, so it is the same
    /// fixed sentence in both columns (Strings.CheckSelectable) and a translation of it would never be shown.
    /// </summary>
    public static readonly IReadOnlySet<string> Excluded = new HashSet<string>(StringComparer.Ordinal) { "core.lang.notavailable" };

    /// <summary>
    /// The assemblies that hold string tables, by the AssemblyName of their projects (the command line is "pcmi", the window is "PCMieru"). The tool references each of them; one that is not
    /// found is skipped, and a test compares this list with the projects of src, so a table in an assembly missing here is caught by the build, not by a translator.
    /// </summary>
    public static readonly IReadOnlyList<string> AssemblyNames = ["PcMieru.Core", "PcMieru.Checks", "pcmi", "PCMieru", "PcMieru.Update"];

    private readonly SortedDictionary<string, StringEntry> _byKey = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _groups = new(StringComparer.Ordinal);

    /// <summary>The entries (the table), sorted by key. The same key given twice with the same text is one entry; with different text it throws.</summary>
    public SourceCatalog(IEnumerable<StringEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (_byKey.TryGetValue(entry.Key, out var existing))
            {
                if (existing != entry)
                {
                    throw new InvalidOperationException($"String key '{entry.Key}' is defined twice with different text.");
                }

                continue;
            }

            _byKey[entry.Key] = entry;
        }

        // The app's own functions (EnglishOfForm and the rest) read the process-wide table.
        Strings.Register(_byKey.Values.ToArray());

        var problems = new List<string>();
        foreach (var key in _byKey.Keys)
        {
            if (PluralRules.OfFormKey(key) is not null)
            {
                _groups.Add(BaseOf(key)!);
            }
        }

        foreach (var group in _groups)
        {
            if (!_byKey.ContainsKey(group + "#other") && !_byKey.ContainsKey(group))
            {
                problems.Add($"'{group}' has plural forms but neither '{group}#other' nor '{group}': the English cannot say anything for the other numbers.");
            }
        }

        // The rules the runtime relies on (a form that may stand for more than the number 1 must show the count, a placeholder name is the whole text between the braces), kept true by the table itself.
        foreach (var entry in _byKey.Values)
        {
            if (PluralRules.OfFormKey(entry.Key) is not null && !Strings.Placeholders(entry.En).Contains("count"))
            {
                problems.Add($"'{entry.Key}' is a plural form but its English has no {{count}}: no translation of it could tell which number it describes.");
            }

            foreach (var (column, text) in new[] { ("English", entry.En), ("Japanese", entry.Ja) })
            {
                foreach (var name in Strings.Placeholders(text))
                {
                    if (name.Contains(':'))
                    {
                        problems.Add($"'{entry.Key}' ({column}) has the placeholder '{{{name}}}': a placeholder name is everything between the braces, so a format part after ':' is never applied.");
                    }
                }
            }
        }

        Problems = problems;
    }

    public IReadOnlyList<StringEntry> Entries => _byKey.Values.ToArray();

    /// <summary>Faults of the English table itself (a plural group with no "other" form, a form whose English has no {count}, a placeholder name with a colon); empty when it is fine.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The bases of the plural groups (<c>files</c> for <c>files#one</c> and <c>files#other</c>), sorted.</summary>
    public IReadOnlyCollection<string> Groups => _groups;

    /// <summary>The key without its <c>#category</c> suffix, or null for a key that is not a plural form.</summary>
    public static string? BaseOf(string key) => PluralRules.OfFormKey(key) is null ? null : key[..key.LastIndexOf('#')];

    public bool IsRegistered(string key) => _byKey.ContainsKey(key);

    /// <summary>Every shipped string table, found by reflection (a static field, property or parameterless method that gives StringEntry values, and the Texts of the command line's commands).</summary>
    public static SourceCatalog Discover() => new(DiscoverEntries());

    private static List<StringEntry> DiscoverEntries()
    {
        var found = new List<StringEntry>();
        foreach (var name in AssemblyNames)
        {
            Assembly assembly;
            try
            {
                assembly = Assembly.Load(name);
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                continue;
            }

            foreach (var type in TypesOf(assembly))
            {
                // Strings itself answers "everything registered so far", which would make the result depend on what ran before.
                if (type == typeof(Strings) || type.ContainsGenericParameters)
                {
                    continue;
                }

                CollectFrom(type, found);
            }
        }

        return found;
    }

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>().ToArray();
        }
    }

    private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static void CollectFrom(Type type, List<StringEntry> found)
    {
        foreach (var field in type.GetFields(StaticMembers))
        {
            if (Wanted(field.FieldType))
            {
                Take(() => field.GetValue(null), found);
            }
        }

        foreach (var property in type.GetProperties(StaticMembers))
        {
            if (property.GetIndexParameters().Length == 0 && property.CanRead && Wanted(property.PropertyType))
            {
                Take(() => property.GetValue(null), found);
            }
        }

        foreach (var method in type.GetMethods(StaticMembers))
        {
            if (method.GetParameters().Length == 0 && !method.IsGenericMethodDefinition && Wanted(method.ReturnType))
            {
                Take(() => method.Invoke(null, null), found);
            }
        }
    }

    /// <summary>A sequence of StringEntry, or a sequence of something that has a <c>Texts</c> of them (the command line's ICliCommand).</summary>
    private static bool Wanted(Type type)
    {
        var element = ElementOf(type);
        return element == typeof(StringEntry) || (element is { IsValueType: false } && TextsOf(element) is not null);
    }

    private static Type? ElementOf(Type type) =>
        type.GetInterfaces().Append(type)
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .FirstOrDefault();

    /// <summary>The <c>Texts</c> property of a type (its own, or the one its interface declares), when it gives StringEntry values.</summary>
    private static PropertyInfo? TextsOf(Type type)
    {
        foreach (var candidate in type.GetInterfaces().Prepend(type))
        {
            var property = candidate.GetProperty("Texts", BindingFlags.Instance | BindingFlags.Public);
            if (property is not null && ElementOf(property.PropertyType) == typeof(StringEntry))
            {
                return property;
            }
        }

        return null;
    }

    private static void Take(Func<object?> read, List<StringEntry> found)
    {
        object? value;
        try
        {
            value = read();
        }
        catch (Exception e) when (e is TargetInvocationException or TypeInitializationException or InvalidOperationException or NotSupportedException)
        {
            // A table that cannot be read would silently be missing from every export; say so.
            throw new InvalidOperationException("A string table could not be read: " + (e.InnerException ?? e).Message, e);
        }

        switch (value)
        {
            case IEnumerable<StringEntry> entries:
                found.AddRange(entries);
                break;
            case System.Collections.IEnumerable items:
                foreach (var item in items)
                {
                    if (item is not null && TextsOf(item.GetType())?.GetValue(item) is IEnumerable<StringEntry> own)
                    {
                        found.AddRange(own);
                    }
                }

                break;
        }
    }

    /// <summary>What a key of a translation file is. A plural form of a registered text (<c>files#few</c>, even in a language that does not use it) is a form, not an orphan.</summary>
    public KeyKind Classify(string key)
    {
        if (PluralRules.OfFormKey(key) is not null)
        {
            var group = BaseOf(key)!;
            return _byKey.ContainsKey(group) || _groups.Contains(group) ? KeyKind.Form : KeyKind.Orphan;
        }

        return _byKey.ContainsKey(key) ? KeyKind.Plain : KeyKind.Orphan;
    }

    /// <summary>The English a translation of the key is made from and hashed against (<see cref="Strings.EnglishOfForm"/>), or null for an orphan.</summary>
    public string? EnglishOf(string key) => Classify(key) switch
    {
        KeyKind.Plain => Strings.EnglishOfForm(key, key),
        KeyKind.Form => Strings.EnglishOfForm(BaseOf(key)!, key),
        _ => null,
    };

    /// <summary>The Japanese beside it: the form's own, else that of <c>group#other</c>, else that of the plain key (the same order the English follows).</summary>
    public string? JapaneseOf(string key)
    {
        var group = BaseOf(key);
        if (_byKey.TryGetValue(key, out var own))
        {
            return own.Ja;
        }

        if (group is null)
        {
            return null;
        }

        return _byKey.TryGetValue(group + "#other", out var other) ? other.Ja
            : _byKey.TryGetValue(group, out var plain) ? plain.Ja
            : null;
    }

    /// <summary>The key's own English is its text, the English of <c>group#other</c>, or that of the plain key.</summary>
    private string OriginOf(string key)
    {
        var group = BaseOf(key);
        return _byKey.ContainsKey(key) ? "own"
            : group is not null && _byKey.ContainsKey(group + "#other") ? "other"
            : "plain";
    }

    /// <summary>Everything a translator of <paramref name="language"/> has to write: each plain text, and for a plural group one form per required category. Sorted by key.</summary>
    public IReadOnlyList<Slot> Slots(Language language)
    {
        var slots = new SortedDictionary<string, Slot>(StringComparer.Ordinal);
        foreach (var entry in _byKey.Values)
        {
            if (Excluded.Contains(entry.Key) || PluralRules.OfFormKey(entry.Key) is not null)
            {
                continue;
            }

            slots[entry.Key] = new Slot(entry.Key, null, null, Strings.EnglishOfForm(entry.Key, entry.Key) ?? entry.En, entry.Ja, "own");
        }

        foreach (var group in _groups)
        {
            if (Excluded.Contains(group))
            {
                continue;
            }

            foreach (var category in PluralPlan.Required(language))
            {
                var key = group + PluralRules.Suffix(category);
                var english = Strings.EnglishOfForm(group, key);
                if (english is null)
                {
                    continue;
                }

                slots[key] = new Slot(key, group, category, english, JapaneseOf(key) ?? english, OriginOf(key));
            }
        }

        return slots.Values.ToArray();
    }
}

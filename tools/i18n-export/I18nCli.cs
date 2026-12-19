using System.Globalization;
using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>
/// The command line of the translation tooling. Exit codes: 0 = done / no errors (warnings may be printed), 1 = the translations have errors (validate) or were refused (import),
/// 2 = the command line or the environment is wrong (unknown command, language, folder, unreadable file).
/// </summary>
public static class I18nCli
{
    public const string Usage = """
        i18n-export: translation tooling of PC Mieru

          export <tag> [--todo] [--out <file>] [--dir <i18n folder>]
              The strings a translator of <tag> has to write, as JSON: English, Japanese, placeholders, plural categories,
              the hash to record, and what the file has now (status: missing, translated, stale, invalid, damaged).
              --todo leaves out the entries that are already translated.
          import <tag> <file> [--partial] [--dry-run] [--src-version <v>] [--dir <i18n folder>]
              Writes the received translations into <dir>/<tag>.json, recording each against the CURRENT English.
              One refused entry stops everything (nothing written) unless --partial.
          validate [<tag>|all] [--strict] [--complete] [--dir <i18n folder>]
              Checks the file(s): JSON, placeholders, {count} of plural forms, empty text (errors); orphan keys, stale entries
              (warnings; errors with --strict), length over +100%, English copies, a lost line break (warnings). Errors also: a lost "|" where the English has one,
              a changed file-filter pattern, unpaired braces, control characters and invisible direction marks. --complete: a missing entry is an error.

        <tag> is one of: de es fr ko pt-BR ru zh-Hans zh-Hant. The i18n folder is found from the current folder
        (src/PcMieru.Core/Localization/i18n) unless --dir is given.
        Exit code: 0 ok, 1 translation errors, 2 wrong command line or unreadable input.
        """;

    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "--todo", "--partial", "--dry-run", "--strict", "--complete", "--help" };
    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal) { "--out", "--dir", "--src-version" };

    /// <param name="catalog">The English table; null = every shipped table (<see cref="SourceCatalog.Discover"/>). Tests give a small one.</param>
    public static int Run(string[] args, TextWriter output, TextWriter error, SourceCatalog? catalog = null)
    {
        var positional = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (Flags.Contains(arg))
            {
                flags.Add(arg);
            }
            else if (Valued.Contains(arg))
            {
                if (i + 1 >= args.Length)
                {
                    return Fail(error, $"{arg} needs a value.");
                }

                options[arg] = args[++i];
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                return Fail(error, $"unknown option {arg}.");
            }
            else
            {
                positional.Add(arg);
            }
        }

        if (positional.Count == 0 || flags.Contains("--help"))
        {
            (positional.Count == 0 && !flags.Contains("--help") ? error : output).WriteLine(Usage);
            return positional.Count == 0 && !flags.Contains("--help") ? 2 : 0;
        }

        try
        {
            catalog ??= SourceCatalog.Discover();
            return positional[0] switch
            {
                "export" => RunExport(positional, options, flags, catalog, output, error),
                "import" => RunImport(positional, options, flags, catalog, output, error),
                "validate" => RunValidate(positional, options, flags, catalog, output, error),
                _ => Fail(error, $"unknown command '{positional[0]}'."),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return Fail(error, e.Message);
        }
    }

    private static int RunExport(List<string> positional, Dictionary<string, string> options, HashSet<string> flags, SourceCatalog catalog, TextWriter output, TextWriter error)
    {
        if (positional.Count != 2)
        {
            return Fail(error, "usage: export <tag> [--todo] [--out <file>]");
        }

        if (!TryLanguage(positional[1], out var language, out var message))
        {
            return Fail(error, message);
        }

        if (!TryDirectory(options, mustExist: false, out var directory, out message))
        {
            return Fail(error, message);
        }

        var file = TranslationFile.Read(PathOf(directory, language));
        if (file.Problems.Any(p => p.IsError))
        {
            return Fail(error, $"{LanguageTags.ToTag(language)}.json is not readable: {file.Problems.First(p => p.IsError).Message}");
        }

        var json = Exporter.Export(catalog, language, file, flags.Contains("--todo"));
        if (options.TryGetValue("--out", out var target))
        {
            if (OutTarget.DeviceRefusal(target) is { } device)
            {
                return Fail(error, device);
            }

            // The export is a work order, the file in the folder is the result: writing the one over the other would throw the translations away.
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(PathOf(directory, language)), StringComparison.OrdinalIgnoreCase))
            {
                return Fail(error, $"--out points at {PathOf(directory, language)}, the translation file itself; give another file name.");
            }

            if (OutTarget.Refusal(target, directory) is { } refusal)
            {
                return Fail(error, refusal);
            }

            TranslationFile.WriteAtomic(target, json);
        }
        else
        {
            output.Write(json);
        }

        return 0;
    }

    private static int RunImport(List<string> positional, Dictionary<string, string> options, HashSet<string> flags, SourceCatalog catalog, TextWriter output, TextWriter error)
    {
        if (positional.Count != 3)
        {
            return Fail(error, "usage: import <tag> <file> [--partial] [--dry-run]");
        }

        if (!TryLanguage(positional[1], out var language, out var message))
        {
            return Fail(error, message);
        }

        if (!TryDirectory(options, mustExist: true, out var directory, out message))
        {
            return Fail(error, message);
        }

        if (!File.Exists(positional[2]))
        {
            return Fail(error, $"{positional[2]} does not exist.");
        }

        if (new FileInfo(positional[2]).Length > MaxInputBytes)
        {
            return Fail(error, $"{positional[2]} is larger than {MaxInputBytes / (1024 * 1024)} MB; the app would not read a translation file that big either.");
        }

        // strict: a byte sequence that is not UTF-8 would otherwise become U+FFFD and be imported as if the translator had written it. ReadAllText is not used: it would honour a UTF-16 or UTF-32
        // byte order mark and decode that leniently; like the app, only a UTF-8 mark is skipped and everything else must be UTF-8.
        string text;
        try
        {
            var bytes = File.ReadAllBytes(positional[2]);
            var start = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            text = new System.Text.UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
        }
        catch (System.Text.DecoderFallbackException)
        {
            return Fail(error, $"{positional[2]} is not valid UTF-8 (save the file as UTF-8 and import it again).");
        }

        if (!Importer.TryParse(text, out var incoming, out message))
        {
            return Fail(error, message);
        }

        var path = PathOf(directory, language);
        var result = Importer.Merge(catalog, language, TranslationFile.Read(path), incoming, flags.Contains("--partial"), options.GetValueOrDefault("--src-version"));
        var tag = LanguageTags.ToTag(language);
        Print(output, tag, result.Findings);
        if (result.Content is null)
        {
            output.WriteLine($"{tag}: nothing written ({result.Rejected} refused).");
            return result.Rejected > 0 ? 1 : 0;
        }

        if (!flags.Contains("--dry-run"))
        {
            var before = File.Exists(path) ? File.ReadAllText(path, System.Text.Encoding.UTF8) : null;
            if (!string.Equals(before, result.Content, StringComparison.Ordinal))
            {
                TranslationFile.WriteAtomic(path, result.Content);
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{tag}: {result.Accepted} written, {result.Rejected} refused{(flags.Contains("--dry-run") ? " (dry run: file not changed)" : string.Empty)}."));
        return result.Rejected > 0 ? 1 : 0;
    }

    /// <summary>The same cap the app puts on one translation file (TranslationOverlay), so an import that is larger could never be shown.</summary>
    public const int MaxInputBytes = 16 * 1024 * 1024;

    private static int RunValidate(List<string> positional, Dictionary<string, string> options, HashSet<string> flags, SourceCatalog catalog, TextWriter output, TextWriter error)
    {
        if (positional.Count > 2)
        {
            return Fail(error, "usage: validate [<tag>|all] [--strict] [--complete]");
        }

        var languages = new List<Language>();
        if (positional.Count == 1 || positional[1] == "all")
        {
            languages.AddRange(PluralPlan.TranslationLanguages);
        }
        else if (TryLanguage(positional[1], out var one, out var message))
        {
            languages.Add(one);
        }
        else
        {
            return Fail(error, message);
        }

        if (!TryDirectory(options, mustExist: true, out var directory, out var directoryMessage))
        {
            return Fail(error, directoryMessage);
        }

        var errors = 0;
        foreach (var language in languages)
        {
            var report = Validator.Validate(catalog, language, TranslationFile.Read(PathOf(directory, language)), flags.Contains("--strict"), flags.Contains("--complete"));
            Print(output, report.Tag, report.Findings);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{report.Tag}: {report.Translated}/{report.Total} translated, {report.Entries} entries, {report.Errors} errors, {report.Warnings} warnings."));
            errors += report.Errors;
        }

        return errors > 0 ? 1 : 0;
    }

    private static void Print(TextWriter output, string tag, IEnumerable<Finding> findings)
    {
        foreach (var f in findings)
        {
            var where = f.Key.Length == 0 ? tag : tag + " " + f.Key;
            output.WriteLine($"{(f.Severity == Severity.Error ? "ERROR" : "warn ")} [{f.Code}] {where}: {f.Message}");
        }
    }

    private static bool TryLanguage(string text, out Language language, out string message)
    {
        message = string.Empty;
        if (LanguageTags.TryParse(text, out language) && PluralPlan.TranslationLanguages.Contains(language))
        {
            return true;
        }

        message = $"'{text}' is not a language that is translated here; use one of: {string.Join(" ", PluralPlan.TranslationLanguages.Select(LanguageTags.ToTag))}.";
        return false;
    }

    private static string PathOf(string directory, Language language) => Path.Combine(directory, LanguageTags.ToTag(language) + ".json");

    private static bool TryDirectory(Dictionary<string, string> options, bool mustExist, out string directory, out string message)
    {
        message = string.Empty;
        directory = options.TryGetValue("--dir", out var given) ? given : Locate() ?? string.Empty;
        if (directory.Length == 0)
        {
            message = "the i18n folder (src/PcMieru.Core/Localization/i18n) was not found from here; give --dir.";
            return false;
        }

        if (mustExist && !Directory.Exists(directory))
        {
            message = $"{directory} does not exist.";
            return false;
        }

        return true;
    }

    /// <summary>The shipped translation folder, found by walking up from the current folder and from the tool's own folder.</summary>
    public static string? Locate()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "src", "PcMieru.Core", "Localization", "i18n");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine("i18n-export: " + message);
        return 2;
    }
}

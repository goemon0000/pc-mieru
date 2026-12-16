using System.Text.Json;
using PcMieru.Core;

namespace PcMieru.I18nExport;

/// <summary>
/// Where <c>export --out</c> may write. The export is a work order and must never land on a translation, on something a translator already filled in, or on a device.
/// The content rule is the one that protects: an existing file is overwritten only when it is positively an unfilled work order of this export. The rules about names
/// (a language's file in the i18n folder, a device name) are best effort on top of it, so that the message can say what is wrong.
/// </summary>
internal static class OutTarget
{
    /// <summary>The format the export writes and the only existing file it may replace.</summary>
    public const string Format = "pc-mieru-i18n-export/1";

    /// <summary>The names Windows treats as devices, with or without an extension ("NUL", "con.json"); COM and LPT also with the superscript digits (COM¹ is COM1 to the file system).</summary>
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>
    /// A reserved device name ("NUL", "con.json", "COM1:", "COM\u00B9") or a device path (<c>\\.\NUL</c>, <c>\\.\pipe\x</c>, <c>\\?\C:\x</c>) is no file. Looked at on the text as typed, before any path is
    /// resolved (Path.GetFullPath turns "NUL" into a device path that has no folder, and rejects some of the forms). Null on other systems and for every ordinary file name.
    /// </summary>
    public static string? DeviceRefusal(string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var text = target.Replace('/', '\\');
        var isDevicePath = text.StartsWith(@"\\.\", StringComparison.Ordinal) || text.StartsWith(@"\\?\", StringComparison.Ordinal);
        if (!isDevicePath)
        {
            // "NUL:" and "COM1:" are the device with a colon; "C:NUL" is the device on a drive; a trailing space or dot is dropped by Windows ("NUL." is NUL).
            var trimmed = text.TrimEnd(' ', '.', ':');
            var segment = trimmed[(trimmed.LastIndexOfAny(['\\', ':']) + 1)..];
            var stem = segment.Split('.')[0].TrimEnd(' ');
            if (!ReservedDeviceNames.Contains(stem))
            {
                return null;
            }
        }

        return $"--out '{target}' is a reserved Windows device name or a device path (CON, PRN, AUX, NUL, COM1-9, LPT1-9, \\\\.\\ and \\\\?\\ paths), not a file; give a file name such as todo.json. "
            + $"(--out '{target}' は Windows の予約済みの装置名または装置パス（\\\\.\\、\\\\?\\）で、ファイルではありません。todo.json のようなファイル名を指定してください。)";
    }

    /// <summary>
    /// Why <paramref name="target"/> may not be written, or null. Refused: any <c>&lt;tag&gt;.json</c> of a language in the i18n folder (by name, also through a junction, a link or
    /// <c>\\localhost\C$</c>), a folder, and every existing file that is not an unfilled work order of this export (<see cref="IsUnfilledWorkOrder"/>: a translation, an answer a translator
    /// filled in, a file of another format, a file that does not parse, one that is too big to judge).
    /// </summary>
    public static string? Refusal(string target, string directory)
    {
        var full = LocalName(Path.GetFullPath(target));
        var name = Path.GetFileName(full);
        var folder = Canonical(Path.GetDirectoryName(full) ?? string.Empty);
        if (string.Equals(folder, Canonical(directory), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetExtension(name), ".json", StringComparison.OrdinalIgnoreCase)
            && LanguageTags.TryParse(Path.GetFileNameWithoutExtension(name), out _))
        {
            return $"--out points at {full}, the translation file of another language (or of this one, reached by another way) in the i18n folder; give a file name outside it. "
                + $"(--out は i18n フォルダーの別の言語（または別経路で同じ言語）の翻訳ファイル {full} を指しています。フォルダーの外のファイル名を指定してください。)";
        }

        if (Directory.Exists(full))
        {
            return $"--out points at {full}, which is a folder; give a file name. (--out の {full} はフォルダーです。ファイル名を指定してください。)";
        }

        if (File.Exists(full) && !IsUnfilledWorkOrder(full))
        {
            return $"--out points at {full}, which already exists and is not an unfilled work order of this export (it may be a translation, an answer that was filled in, or another file); "
                + "it is not overwritten. Give another file name, or delete it yourself if you are sure. "
                + $"(--out の {full} は既にあり、このエクスポートの未記入の作業指示書ではありません（翻訳・記入済みの回答・別のファイルかもしれません）。上書きしません。"
                + "別のファイル名を指定するか、不要と確かめたうえで自分で削除してください。)";
        }

        return null;
    }

    /// <summary>
    /// True only for a file that is positively a work order of this export that nobody has filled in: strict JSON of at most <see cref="I18nCli.MaxInputBytes"/>, an object whose
    /// <c>format</c> is <see cref="Format"/> and whose <c>entries</c> is an array in which no element carries a <c>t</c>, <c>text</c> or <c>translation</c> (that is an answer the Importer accepts).
    /// Everything else, an unreadable file included, is false: the export then refuses to write over it.
    /// </summary>
    public static bool IsUnfilledWorkOrder(string path)
    {
        try
        {
            if (new FileInfo(path).Length > I18nCli.MaxInputBytes)
            {
                return false;
            }

            var bytes = File.ReadAllBytes(path);
            var skip = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            using var document = JsonDocument.Parse(bytes.AsMemory(skip));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format
                || !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var element in entries.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                if (element.TryGetProperty("t", out _) || element.TryGetProperty("text", out _) || element.TryGetProperty("translation", out _))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The same place spelled as a local path: <c>\\localhost\C$\x</c> (also 127.0.0.1 and this machine's name) is <c>C:\x</c>. Other paths are returned as they are.</summary>
    private static string LocalName(string full)
    {
        if (!OperatingSystem.IsWindows() || !full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return full;
        }

        var parts = full[2..].Split('\\', 3);
        if (parts.Length >= 2 && parts[1].Length == 2 && parts[1][1] == '$' && char.IsAsciiLetter(parts[1][0])
            && (parts[0].Equals("localhost", StringComparison.OrdinalIgnoreCase) || parts[0] == "127.0.0.1" || parts[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)))
        {
            return parts[1][0] + @":\" + (parts.Length == 3 ? parts[2] : string.Empty);
        }

        return full;
    }

    /// <summary>The folder with every link and junction on the way followed, as far as they can be read (a path that does not exist yet is kept as it is). No trailing separator.</summary>
    private static string Canonical(string path, int depth = 0)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (depth > 8)
        {
            return full;
        }

        for (var dir = new DirectoryInfo(full); dir is not null; dir = dir.Parent)
        {
            FileSystemInfo? resolved;
            try
            {
                resolved = dir.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                continue;
            }

            if (resolved is not null)
            {
                var rest = Path.GetRelativePath(dir.FullName, full);
                return Canonical(rest == "." ? resolved.FullName : Path.Combine(resolved.FullName, rest), depth + 1);
            }
        }

        return LocalName(full);
    }
}

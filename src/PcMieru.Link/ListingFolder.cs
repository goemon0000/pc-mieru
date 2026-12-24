using System.Globalization;
using System.Text;
using PcMieru.Core.Resale;

namespace PcMieru.Link;

public enum ListingMissingReason { Disconnected, Timeout, Refused, Damaged, Write, Cancelled, Different }

/// <summary>A file that results named and that is not in the folder.</summary>
public sealed record ListingMissing(string Name, ListingMissingReason Reason);

public enum ListingCondition
{
    /// <summary>The device sent no condition file.</summary>
    Absent,

    /// <summary>Read by the same check as an import: <see cref="ListingResult.Condition"/> is set.</summary>
    Accepted,

    /// <summary>The file is kept among the records but is not a result: <see cref="ListingResult.ConditionError"/> says why.</summary>
    Rejected,
}

/// <param name="Folder">The folder that was made.</param>
/// <param name="Written">Paths relative to the folder.</param>
public sealed record ListingResult(
    string Folder,
    IReadOnlyList<string> Written,
    IReadOnlyList<ListingMissing> Missing,
    bool HasText,
    bool HasCard,
    ListingCondition ConditionState,
    ConditionDocument? Condition,
    ResaleErrorCode? ConditionError);

/// <param name="Folder">The records folder.</param>
/// <param name="Written">Names of the files made now.</param>
/// <param name="Kept">Names of the files that were there already with the same content.</param>
public sealed record RecordsResult(
    string Folder, IReadOnlyList<string> Written, IReadOnlyList<string> Kept, IReadOnlyList<ListingMissing> Missing);

/// <summary>One folder per PC. Nothing that already exists is ever overwritten.</summary>
public static class ListingFolder
{
    private const string Text = "出品文.txt"; // i18n-ok: protocol
    private const string Card = "出品カード.png"; // i18n-ok: protocol
    private const string Screens = "画面"; // i18n-ok: protocol
    private const string Photos = "外観写真"; // i18n-ok: protocol
    private const string Records = "記録"; // i18n-ok: protocol
    private const int MaxModel = 60;

    private static readonly Lock Naming = new();

    /// <summary>Documents\PCMieru\出品, wherever Documents has been moved to.</summary>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        "PCMieru",
        "出品"); // i18n-ok: protocol

    /// <summary>The model name as a part of a folder name. The device chose it, so it must not be able to choose a place.</summary>
    internal static string SafeModel(string? model)
    {
        var clean = new StringBuilder();
        foreach (var rune in (model ?? "").EnumerateRunes())
        {
            if (rune.Value == 0xFFFD || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            var part = rune.IsBmp && "<>:\"/\\|?*".Contains((char)rune.Value, StringComparison.Ordinal) ? "_" : rune.ToString();
            if (clean.Length + part.Length > MaxModel)
            {
                break;
            }

            clean.Append(part);
        }

        // Dots at the ends go first, so that a name of dots alone becomes empty rather than "_".
        var name = clean.ToString().Trim(' ', '.').Replace("..", "_", StringComparison.Ordinal).Trim(' ', '.');
        if (name.Length == 0)
        {
            return "PC";
        }

        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && stem[3] is (>= '0' and <= '9') or '¹' or '²' or '³');
        return reserved ? "_" + name : name;
    }

    internal static async Task<ListingResult> SaveAsync(
        string root,
        string? model,
        DateTime now,
        IReadOnlyList<LinkFile> files,
        Func<LinkFile, CancellationToken, Task<byte[]>> fetch,
        CancellationToken ct)
    {
        var folder = Create(root, $"{SafeModel(model)} {now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}");
        var written = new List<string>();
        var missing = new List<ListingMissing>();
        var condition = ListingCondition.Absent;
        ConditionDocument? document = null;
        ResaleErrorCode? conditionError = null;
        var (text, card) = (false, false);
        ListingMissingReason? stopped = null;

        // Screen pictures last, so a lost connection costs them first. Within a kind the names end in date and time, so
        // the newest comes first and gets the plain name.
        foreach (var file in files.OrderBy(f => f.Name.StartsWith("pcm-screen-", StringComparison.Ordinal))
            .ThenByDescending(f => f.Name, StringComparer.Ordinal))
        {
            if (ct.IsCancellationRequested)
            {
                stopped = ListingMissingReason.Cancelled;
            }

            if (stopped is { } reason)
            {
                missing.Add(new ListingMissing(file.Name, reason));
                continue;
            }

            byte[] data;
            try
            {
                data = await fetch(file, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stopped = ListingMissingReason.Cancelled;
                missing.Add(new ListingMissing(file.Name, ListingMissingReason.Cancelled));
                continue;
            }
            catch (LinkException e)
            {
                missing.Add(new ListingMissing(file.Name, Why(e)));
                continue;
            }

            var kind = file.Name.Split('-')[1];
            var (place, name) = (kind, Path.GetExtension(file.Name)) switch
            {
                ("listing", ".txt") when !text => ("", Text),
                ("card", ".png") when !card => ("", Card),
                ("screen", ".png") => (Screens, file.Name),
                _ => (Records, file.Name),
            };

            if (kind == "condition" && file.Name.EndsWith(".json", StringComparison.Ordinal) && condition != ListingCondition.Accepted)
            {
                try
                {
                    document = ConditionImporter.Import(data);
                    (condition, conditionError) = (ListingCondition.Accepted, null);
                }
                catch (ResaleImportException e)
                {
                    (condition, conditionError) = (ListingCondition.Rejected, e.Code);
                }
            }

            if (!Write(Path.Combine(folder, place, name), data))
            {
                missing.Add(new ListingMissing(file.Name, ListingMissingReason.Write));
                continue;
            }

            written.Add(Path.Combine(place, name));
            text |= name == Text;
            card |= name == Card;
        }

        return new ListingResult(folder, written, missing, text, card, condition, document, conditionError);
    }

    /// <summary>Only what an erase boot has to give: its records and screen pictures. Anything else is left where it is.</summary>
    internal static async Task<RecordsResult> SaveRecordsAsync(
        string root,
        IReadOnlyList<LinkFile> files,
        Func<LinkFile, CancellationToken, Task<byte[]>> fetch,
        CancellationToken ct)
    {
        var folder = Path.Combine(root, Records);
        var written = new List<string>();
        var kept = new List<string>();
        var missing = new List<ListingMissing>();
        var wanted = files.Where(f => f.Name.StartsWith("pcm-erase-", StringComparison.Ordinal)
                || f.Name.StartsWith("pcm-screen-", StringComparison.Ordinal))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToArray();
        if (wanted.Length == 0)
        {
            return new RecordsResult(folder, written, kept, missing);
        }

        try
        {
            if (!Path.IsPathFullyQualified(root))
            {
                throw new LinkException(LinkError.Folder);
            }

            Directory.CreateDirectory(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new LinkException(LinkError.Folder);
        }

        foreach (var file in wanted)
        {
            byte[] data;
            try
            {
                data = await fetch(file, ct).ConfigureAwait(false);
            }
            catch (LinkException e)
            {
                missing.Add(new ListingMissing(file.Name, Why(e)));
                continue;
            }

            var path = Path.Combine(folder, file.Name);
            if (Write(path, data))
            {
                written.Add(file.Name);
                continue;
            }

            switch (Same(path, data))
            {
                case true:
                    kept.Add(file.Name);
                    break;
                case false:
                    missing.Add(new ListingMissing(file.Name, ListingMissingReason.Different));
                    break;
                default:
                    missing.Add(new ListingMissing(file.Name, ListingMissingReason.Write));
                    break;
            }
        }

        return new RecordsResult(folder, written, kept, missing);
    }

    /// <summary>Null when there is no file there that can be read.</summary>
    private static bool? Same(string path, byte[] data)
    {
        try
        {
            var there = new FileInfo(path);
            return !there.Exists ? null : there.Length == data.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ListingMissingReason Why(LinkException e) => e.Error switch
    {
        LinkError.Disconnected or LinkError.Closed => ListingMissingReason.Disconnected,
        LinkError.Timeout => ListingMissingReason.Timeout,
        LinkError.Mismatch or LinkError.Protocol => ListingMissingReason.Damaged,
        _ => ListingMissingReason.Refused,
    };

    private static string Create(string root, string name)
    {
        try
        {
            if (!Path.IsPathFullyQualified(root))
            {
                throw new LinkException(LinkError.Folder);
            }

            lock (Naming)
            {
                var folder = Path.Combine(root, name);
                for (var n = 2; Path.Exists(folder); n++)
                {
                    folder = Path.Combine(root, $"{name} ({n})");
                }

                foreach (var inner in new[] { Screens, Photos, Records })
                {
                    Directory.CreateDirectory(Path.Combine(folder, inner));
                }

                return folder;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new LinkException(LinkError.Folder);
        }
    }

    private static bool Write(string path, byte[] data)
    {
        var made = false;
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                made = true;
                stream.Write(data);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Half a file must not pass for a result. Only the one this call made is removed.
            if (made)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
                {
                }
            }

            return false;
        }
    }
}

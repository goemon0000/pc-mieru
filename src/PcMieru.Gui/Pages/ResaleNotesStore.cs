using System.Diagnostics;
using PcMieru.Core.Resale;

namespace PcMieru.Gui;

/// <summary>
/// The file one set of listing notes is kept in. Two windows can have the same file open: each save reads the file again and changes only
/// the fields this window changed since it last read or saved.
/// </summary>
internal sealed class ResaleNotesStore(string? path)
{
    private const int SharingViolation = unchecked((int)0x80070020);

    private ListingDocument _baseline = new();
    private bool _unread;

    /// <summary>Every field of the notes, by its name in the file.</summary>
    internal static readonly (string Name, Func<ListingDocument, string?> Get, Func<ListingDocument, string?, ListingDocument> With)[] Fields =
    [
        ("purchasedAt", n => n.PurchasedAt, (n, v) => n with { PurchasedAt = v }),
        ("purchasedAs", n => n.PurchasedAs, (n, v) => n with { PurchasedAs = v }),
        ("warrantyUntil", n => n.WarrantyUntil, (n, v) => n with { WarrantyUntil = v }),
        ("usage", n => n.Usage, (n, v) => n with { Usage = v }),
        ("smoking", n => n.Smoking, (n, v) => n with { Smoking = v }),
        ("pets", n => n.Pets, (n, v) => n with { Pets = v }),
        ("cosmetic", n => n.Cosmetic, (n, v) => n with { Cosmetic = v }),
        ("defects", n => n.Defects, (n, v) => n with { Defects = v }),
        ("repairs", n => n.Repairs, (n, v) => n with { Repairs = v }),
        ("accessories", n => n.Accessories, (n, v) => n with { Accessories = v }),
        ("osIncluded", n => n.OsIncluded, (n, v) => n with { OsIncluded = v }),
        ("wiped", n => n.Wiped, (n, v) => n with { Wiped = v }),
        ("wipeMethod", n => n.WipeMethod, (n, v) => n with { WipeMethod = v }),
    ];

    /// <summary>True once a file that could not be read was moved aside: its text is not on the screen.</summary>
    public bool SetAside { get; private set; }

    public ListingDocument Read()
    {
        try
        {
            _baseline = ReadFile();
            _unread = false;
            return _baseline;
        }
        catch
        {
            _unread = true;
            throw;
        }
    }

    /// <summary>Saves the valid fields of <paramref name="shown"/> and returns what the screen should show: its own text, with the fields another window changed.</summary>
    public ListingDocument Save(ListingDocument shown)
    {
        if (path is null)
        {
            return shown;
        }

        using var _ = Lock();
        ListingDocument current;
        var baseline = _baseline;
        try
        {
            current = ReadFile();
            _unread = false;
        }
        catch (Exception ex) when (ex is ResaleImportException || (_unread && ex is IOException or UnauthorizedAccessException))
        {
            // Nothing to compare with: everything on this screen is kept, and the file is moved aside.
            _unread = true;
            current = baseline = new();
        }

        var file = current;
        foreach (var (name, get, with) in Fields)
        {
            var text = get(shown);
            var mine = Normalize(name, text);
            if (!IsValid(name, mine) || mine == get(baseline))
            {
                // An invalid text stays on this screen only. An unchanged field follows the file.
                if (IsValid(name, mine) && get(current) != mine)
                {
                    shown = with(shown, get(current));
                }

                continue;
            }

            file = with(file, mine);
        }

        WriteFile(file);
        return shown;
    }

    /// <summary>Removes the notes, whatever another window saved.</summary>
    public void Clear()
    {
        if (path is not null)
        {
            using var _ = Lock();
            WriteFile(new());
        }
    }

    public void Write(ListingDocument notes)
    {
        if (path is not null)
        {
            using var _ = Lock();
            WriteFile(notes);
        }
    }

    private static string? Normalize(string name, string? value) =>
        string.IsNullOrEmpty(value) ? null : name is "purchasedAt" or "warrantyUntil" ? value : ConditionImporter.NormalizeListingText(value);

    private static bool IsValid(string name, string? value) => value is null || name switch
    {
        "purchasedAt" or "warrantyUntil" => ConditionImporter.ValidateListingDate(name, value) is null,
        "purchasedAs" or "smoking" or "pets" or "wiped" => true, // from a list
        _ => ConditionImporter.ValidateListingText(name, value) is null,
    };

    private ListingDocument ReadFile()
    {
        if (path is null)
        {
            return new();
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return ConditionImporter.ImportListing(bytes.ToArray());
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
    }

    private void WriteFile(ListingDocument notes)
    {
        var bytes = ConditionImporter.ExportListing(notes);
        if (_unread)
        {
            // What could not be read may still be the seller's text: set it aside before the first save.
            if (File.Exists(path))
            {
                File.Move(path!, path + ".unread-" + Guid.NewGuid().ToString("N"));
                SetAside = true;
            }

            _unread = false;
        }

        if (notes == new ListingDocument())
        {
            File.Delete(path!);
            _baseline = notes;
            return;
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path!, overwrite: true);
            _baseline = notes;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Held from the read to the write, so another window's save cannot fall in between. A file, because it also works between a normal and an elevated window.</summary>
    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when ((ex is IOException && ex.HResult == SharingViolation && waited.ElapsedMilliseconds < 1000) ||
                (ex is UnauthorizedAccessException && waited.ElapsedMilliseconds < 100))
            {
                // Access denied for a moment is the other window's lock file being deleted.
                Thread.Sleep(10);
            }
        }
    }
}

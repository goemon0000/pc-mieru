using PcMieru.Core.Resale;

namespace PcMieru.Gui;

internal sealed class ResaleNotesStore(string? path)
{
    private bool _unread;

    public ListingDocument Read()
    {
        if (path is null)
        {
            return new();
        }

        try
        {
            return ConditionImporter.ImportListing(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch
        {
            _unread = true;
            throw;
        }
    }

    public void Write(ListingDocument notes)
    {
        if (path is null)
        {
            return;
        }

        var bytes = ConditionImporter.ExportListing(notes);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (_unread)
        {
            // What could not be read may still be the seller's text: set it aside before the first save.
            if (File.Exists(path))
            {
                File.Move(path, path + ".unread-" + Guid.NewGuid().ToString("N"));
            }

            _unread = false;
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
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
}

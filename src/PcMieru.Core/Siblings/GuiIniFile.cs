using System.Text;

namespace PcMieru.Core.Siblings;

/// <summary>
/// gui.ini, the settings file of PCMieru.exe (<c>%LOCALAPPDATA%\PCMieru\gui.ini</c>), as the Parts Life window sees it (DESIGN-C 3 item 4): it reads ONE key, <c>language</c>, and never
/// writes the file. GuiSettings in the GUI is the only writer and takes its path from here, so the two cannot name different files.
/// </summary>
public static class GuiIniFile
{
    /// <summary>Lines read at most (the real file has a few dozen); anything beyond is not looked at.</summary>
    private const int MaxLines = 2000;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCMieru", "gui.ini");

    /// <summary>
    /// The <c>language</c> key of the file at <paramref name="path"/>: the tag of a language that may be chosen (<see cref="Strings.CanSelect"/>: <c>ja</c>, <c>en</c>, and <c>qps</c> for developers; any case). A tag of a language
    /// that is not provided yet (<c>de</c>) is read as no language, exactly as the command lines and the MCP tool refuse it. Null when the file is missing, cannot be read or says anything else; the caller then
    /// changes nothing. The file is opened for reading with sharing, so a save of the GUI at the same moment neither blocks nor is blocked. Like GuiSettings, the last valid line wins.
    /// </summary>
    public static Language? ReadLanguage(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            Language? found = null;
            for (var i = 0; i < MaxLines && reader.ReadLine() is { } line; i++)
            {
                var eq = line.IndexOf('=');
                if (eq <= 0 || !line.AsSpan(0, eq).Trim().Equals("language", StringComparison.Ordinal))
                {
                    continue;
                }

                if (LanguageTags.TryParse(line.AsSpan(eq + 1).Trim().ToString(), out var parsed) && Strings.CanSelect(parsed))
                {
                    found = parsed;
                }
            }

            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The key of the "always start as administrator" choice, as GuiSettings writes it.</summary>
    public const string AdminAlwaysKey = "admin.always";

    /// <summary>
    /// Whether gui.ini says <c>admin.always=1</c> (the last such line wins, as in GuiSettings). False when the file is missing, cannot be read or says anything else: the
    /// option is off unless it was turned on. Read at the very start of the GUI, before the settings object exists; the file is opened for reading with sharing and never written.
    /// </summary>
    public static bool ReadAdminAlways(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var on = false;
            for (var i = 0; i < MaxLines && reader.ReadLine() is { } line; i++)
            {
                var eq = line.IndexOf('=');
                if (eq <= 0 || !line.AsSpan(0, eq).Trim().Equals(AdminAlwaysKey, StringComparison.Ordinal))
                {
                    continue;
                }

                on = line.AsSpan(eq + 1).Trim().Equals("1", StringComparison.Ordinal);
            }

            return on;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

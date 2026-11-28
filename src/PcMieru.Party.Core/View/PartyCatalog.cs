using System.IO;
using System.Text;
using PcMieru.Party.Adventure;
using PcMieru.Party.Game;

namespace PcMieru.Party.View;

/// <summary>
/// The game's own story and adventure tables, the same two files the Parts Life window reads (assets/party/story.json and adventure.json),
/// embedded in this assembly so a reader without a window can hold a save to what the game has (chapter and scene counts, towns, destinations)
/// instead of copying numbers. Read once, on first use. A file that cannot be read is <c>null</c> (the reader reports it as a fault of its own).
/// </summary>
internal sealed class PartyCatalog
{
    private static readonly Lazy<PartyCatalog?> Instance = new(Load);

    private PartyCatalog(Story story, AdventureBook book)
    {
        Story = story;
        Book = book;
    }

    public Story Story { get; }

    public AdventureBook Book { get; }

    public static PartyCatalog? Get() => Instance.Value;

    private static PartyCatalog? Load()
    {
        try
        {
            return new PartyCatalog(
                Story.Parse(ReadResource("PcMieru.Party.Catalog.story.json")),
                AdventureBook.Parse(ReadResource("PcMieru.Party.Catalog.adventure.json")));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(PartyCatalog).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException("missing resource " + name);
        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

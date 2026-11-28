using PcMieru.Party.Import;
using PcMieru.Party.View;

namespace PcMieru.Party.Core.Tests;

/// <summary>The reader holds a save to the game's own tables (embedded story.json and adventure.json), never to numbers copied into the reader.</summary>
public sealed class PartyViewReaderBoundsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "party-viewbounds-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private async Task<PartyViewResult> ReadAsync(string json)
    {
        var paths = new ImportPaths(_root);
        Directory.CreateDirectory(paths.DestinationDir);
        File.WriteAllText(paths.Destination, json);
        return await new PartyViewReader(paths).ReadAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_chapter_a_scene_and_a_town_beyond_the_tables_are_brought_to_the_last_one_with_a_warning()
    {
        var catalog = PartyCatalog.Get();
        Assert.NotNull(catalog);

        var view = await ReadAsync("{\"SaveVersion\":1,\"Chapter\":99999,\"Scene\":99999,\"Adventure\":{\"Town\":99999}}");

        var lastChapter = catalog!.Story.Chapters.Count - 1;
        Assert.Equal(lastChapter, view.Story!.Chapter);
        Assert.Equal(catalog.Story.Chapters[lastChapter].Scenes.Count - 1, view.Story.Scene);
        Assert.Equal(catalog.Book.Towns.Count - 1, view.Adventure!.Town);
        Assert.Contains(view.Warnings, w => w.Code == PartyViewWarningCodes.PartlyUnreadable);
    }

    [Fact]
    public async Task Every_chapter_and_scene_and_every_destination_of_its_own_town_is_accepted_without_a_warning()
    {
        var catalog = PartyCatalog.Get()!;
        for (var c = 0; c < catalog.Story.Chapters.Count; c++)
        {
            var last = catalog.Story.Chapters[c].Scenes.Count - 1;
            var view = await ReadAsync("{\"SaveVersion\":1,\"Chapter\":" + c + ",\"Scene\":" + last + "}");
            Assert.Equal((c, last), (view.Story!.Chapter, view.Story.Scene));
            Assert.Empty(view.Warnings);
        }

        for (var t = 0; t < catalog.Book.Towns.Count; t++)
        {
            foreach (var place in catalog.Book.Towns[t].Places)
            {
                var view = await ReadAsync("{\"SaveVersion\":1,\"Adventure\":{\"Town\":" + t + ",\"Place\":\"" + place.Id + "\"}}");
                Assert.Equal(place.Id, view.Adventure!.Destination);
                Assert.Empty(view.Warnings);
            }
        }
    }
}

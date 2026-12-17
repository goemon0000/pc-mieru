using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Party.Adventure;
using PcMieru.Party.Game;
using PcMieru.Party.Import;
using PcMieru.Party.View;

namespace PcMieru.Cli.Tests;

/// <summary>
/// get_parts_life: the Parts Life save as the window shows it, read and never changed. Every save here is made in a temp folder that stands
/// for %APPDATA% (the owner's real save is never named); each case also proves that nothing of that folder moved, was made or was touched.
/// </summary>
public class McpPartyLifeTests
{
    // ---- a stand-in for %APPDATA% -----------------------------------------------------------------------------------------------------

    private sealed class Roaming : IDisposable
    {
        private readonly TempFolder _folder = new(create: true);

        public string Root => _folder.Path;

        public ImportPaths Paths => new(Root);

        public string State => Paths.Destination;

        public PartyViewReader Reader() => new(Paths);

        public void WriteState(string text)
        {
            Directory.CreateDirectory(Paths.DestinationDir);
            File.WriteAllText(State, text);
        }

        public string WriteOld(ImportOrigin origin, string text)
        {
            var path = Paths.Candidates.Single(c => c.Origin == origin).Path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>Every entry under the folder with its size, last-write time and hash: equal before and after means nothing was touched.</summary>
        public string[] Take() =>
            Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(p => Path.GetRelativePath(Root, p) + "|" + (Directory.Exists(p) ? "dir" : Describe(p)))
                .ToArray();

        private static string Describe(string path) =>
            new FileInfo(path).Length + "|" + File.GetLastWriteTimeUtc(path).Ticks + "|" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

        public void Dispose() => _folder.Dispose();
    }

    private sealed class CountingView(PartyViewResult result) : IReadOnlyPartyView
    {
        public int Reads { get; private set; }

        public Task<PartyViewResult> ReadAsync(CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(result);
        }
    }

    private static string NormalSave()
    {
        var state = new PartyState { SaveVersion = PartyState.CurrentVersion, Chapter = 2, Scene = 3, Journey = 12.34 };
        state.Experience["cpu#0"] = PartyState.ExpForLevel(5) + 1;
        state.Experience["gpu#0"] = PartyState.ExpForLevel(3) + 1;
        state.Experience["memory"] = 0;
        state.Adventure = new AdventureState
        {
            Mode = AdventureMode.Out,
            Phase = TownPhase.Depart,
            Town = 1,
            Place = "scorched-sand",
            Depth = 4,
            Planned = 9,
            Hp = 0.75,
            Fatigue = 0.25,
            Gold = 321,
            Loot = 2,
            Inventory = ["a", "b", "c"],
            Expeditions = 6,
            Returns = 5,
            Wins = 7,
            Losses = 1,
        };
        return state.ToJson();
    }

    private static JsonNode Data(JsonNode result)
    {
        Assert.False((bool)result["isError"]!, result.ToJsonString());
        return result["structuredContent"]!;
    }

    private static string[] Codes(JsonNode data) => data["warnings"]!.AsArray().Select(w => (string)w!["code"]!).ToArray();

    private static async Task<JsonNode> AskAsync(Roaming roaming) => Data(await McpRun.PartyToolAsync(roaming.Reader()));

    private static void AssertNoPath(JsonNode data, Roaming roaming)
    {
        // The decoded string values and property names, not the JSON text: a path in JSON text has doubled backslashes and would never match.
        var texts = Texts(data).ToList();
        foreach (var leak in new[] { roaming.Root, "state.json", "PCMieru", "AppData", "Roaming", ".bad-", ".tmp" })
        {
            Assert.DoesNotContain(texts, t => t.Contains(leak, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static IEnumerable<string> Texts(JsonNode? node)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var s))
            {
                yield return s;
            }
        }
        else if (node is JsonObject obj)
        {
            foreach (var (key, child) in obj)
            {
                yield return key;
                foreach (var t in Texts(child))
                {
                    yield return t;
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
            {
                foreach (var t in Texts(child))
                {
                    yield return t;
                }
            }
        }
    }

    private static void AssertUntouched(string[] before, Roaming roaming)
    {
        var after = roaming.Take();
        Assert.Equal(before, after);
        Assert.DoesNotContain(after, e => e.Contains(".bad-", StringComparison.Ordinal) || e.Contains(".tmp", StringComparison.Ordinal));
    }

    // ---- no save --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_save_is_exists_false_with_a_hint_and_creates_nothing()
    {
        using var roaming = new Roaming();
        var before = roaming.Take();
        var data = await AskAsync(roaming);

        Assert.Equal("pcm-party-view/1", (string)data["format"]!);
        Assert.False((bool)data["exists"]!);
        Assert.Contains("No Parts Life save yet", (string)data["hint"]!, StringComparison.Ordinal);
        Assert.False((bool)data["oldAppSaveNotCarriedOver"]!);
        Assert.Empty(data["warnings"]!.AsArray());
        Assert.Null(data["parts"]);
        Assert.Null(data["story"]);
        Assert.Null(data["adventure"]);
        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
        Assert.Empty(before);
    }

    [Theory]
    [InlineData(ImportOrigin.PartsLife)]
    [InlineData(ImportOrigin.PartsParty)]
    public async Task An_old_app_save_that_is_not_carried_over_is_a_true_flag_and_the_old_file_is_not_touched(ImportOrigin origin)
    {
        using var roaming = new Roaming();
        var old = roaming.WriteOld(origin, "{\"Chapter\":4}");
        var before = roaming.Take();
        var data = await AskAsync(roaming);

        Assert.False((bool)data["exists"]!);
        Assert.True((bool)data["oldAppSaveNotCarriedOver"]!);
        Assert.Contains("old app", (string)data["hint"]!, StringComparison.Ordinal);
        Assert.Empty(data["warnings"]!.AsArray());
        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
        Assert.False(Directory.Exists(roaming.Paths.DestinationDir));
        Assert.Equal("{\"Chapter\":4}", File.ReadAllText(old));
    }

    [Fact]
    public async Task Once_the_new_save_exists_the_old_one_is_not_waiting_any_more()
    {
        using var roaming = new Roaming();
        roaming.WriteOld(ImportOrigin.PartsLife, "{\"Chapter\":4}");
        roaming.WriteOld(ImportOrigin.PartsParty, "{\"Chapter\":1}");
        roaming.WriteState(NormalSave());
        var before = roaming.Take();
        var data = await AskAsync(roaming);

        Assert.True((bool)data["exists"]!);
        Assert.False((bool)data["oldAppSaveNotCarriedOver"]!);
        AssertUntouched(before, roaming);
    }

    // ---- a normal save ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_normal_save_shows_levels_story_and_adventure_and_is_left_exactly_as_it_was()
    {
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        var before = roaming.Take();
        var data = await AskAsync(roaming);

        Assert.Equal("pcm-party-view/1", (string)data["format"]!);
        Assert.True((bool)data["exists"]!);
        Assert.True((bool)data["readable"]!);
        Assert.Empty(data["warnings"]!.AsArray());
        Assert.False((bool)data["oldAppSaveNotCarriedOver"]!);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$", (string)data["savedAt"]!);

        var parts = data["parts"]!.AsArray();
        Assert.Equal(["cpu#0", "gpu#0", "memory"], parts.Select(p => (string)p!["id"]!).ToArray());
        Assert.Equal([5, 3, 1], parts.Select(p => (int)p!["level"]!).ToArray());
        Assert.Equal(["cpu", "gpu", "memory"], parts.Select(p => (string)p!["kind"]!).ToArray());
        foreach (var part in parts)
        {
            var progress = (double)part!["progressToNextLevel"]!;
            Assert.InRange(progress, 0, 1);
        }

        Assert.Equal(2, (int)data["story"]!["chapter"]!);
        Assert.Equal(3, (int)data["story"]!["scene"]!);
        Assert.Equal(12.3, (double)data["story"]!["journey"]!, 6);

        var adventure = data["adventure"]!;
        Assert.Equal("out", (string)adventure["mode"]!);
        Assert.Equal("depart", (string)adventure["phase"]!);
        Assert.Equal(321, (long)adventure["gold"]!);
        Assert.Equal("scorched-sand", (string)adventure["destination"]!);
        Assert.Equal(3, (int)adventure["inventoryCount"]!);
        Assert.Equal(6, (int)adventure["expeditions"]!);
        Assert.Equal(0.75, (double)adventure["hp"]!, 6);

        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
    }

    [Fact]
    public async Task The_answer_carries_no_equipment_log_window_position_language_or_gpu_names()
    {
        using var roaming = new Roaming();
        var state = PartyState.FromJson(NormalSave());
        state.Log.Add("a story line that must not be passed on");
        state.Lang = "ja";
        state.WindowLeft = 123.5;
        state.Adventure!.Equipped["cpu#0"] = ["sword-of-secrets", "", ""];
        roaming.WriteState(state.ToJson());
        var text = (await AskAsync(roaming)).ToJsonString();

        foreach (var absent in new[] { "story line", "WindowLeft", "123.5", "sword-of-secrets", "\"ja\"", "Lang", "Log" })
        {
            Assert.DoesNotContain(absent, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_save_held_open_for_writing_by_the_window_is_read_without_waiting_for_it()
    {
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        // Another process that has the file open for writing (and lets others in): the reader still gets in and does not wait for it.
        using var window = new FileStream(roaming.State, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var data = await AskAsync(roaming);
        Assert.True((bool)data["readable"]!);
        Assert.Empty(data["warnings"]!.AsArray());
    }

    [Fact]
    public async Task The_reader_lets_go_of_the_file_at_once_so_the_window_can_replace_it_between_reads()
    {
        // The replace is POSIX-semantics and passes a handle opened with FileShare.Delete, so what the reader promises is no handle at all:
        // it holds nothing after it has answered, and every replace between two reads succeeds.
        // The replace is the window's own: PartySaveWriter runs the shipped PartyState.WriteAtomic (POSIX-semantics rename plus its short retries), so a stray handle from an antivirus or the indexer does not count against the reader.
        // Because that replace goes through even a file still open with FileShare.Delete, each round also opens the save exclusively right after the read, which is what fails if the reader kept a handle.
        // A bare File.Move measured the machine's scanners as well; a failure here means this process held the file or the shipped save path failed, and the message names the round, the side, the error and the holders.
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        var text = NormalSave();
        var reader = roaming.Reader();
        var writer = new PartySaveWriter(saveBlocked: false);
        var tmp = roaming.State + ".tmp";
        for (var i = 1; i <= 40; i++)
        {
            PartyViewResult view;
            try
            {
                view = await reader.ReadAsync(CancellationToken.None);
            }
            catch (Exception e)
            {
                throw new Xunit.Sdk.XunitException($"Round {i}/40, READ side threw {e.GetType().FullName} (HResult 0x{e.HResult:X8}): {e.Message}. Holders: {FileHolders.Describe(roaming.State, tmp)}", e);
            }

            if (!view.Readable || view.Story!.Chapter != 2)
            {
                var warnings = string.Join(", ", view.Warnings.Select(w => w.Code));
                throw new Xunit.Sdk.XunitException($"Round {i}/40, READ side: readable={view.Readable}, chapter={view.Story?.Chapter.ToString() ?? "none"}, warnings=[{warnings}]. Holders: {FileHolders.Describe(roaming.State, tmp)}");
            }

            // The shipped replace is POSIX-semantics and goes through even a file that is open with FileShare.Delete, so it cannot see a handle the reader forgot to close.
            // Opening the save exclusively can: it fails while any handle is open. A few short retries tolerate a scanner's brief hold; a handle of the reader's own never lets go.
            var exclusiveError = TryOpenExclusively(roaming.State);
            if (exclusiveError is not null)
            {
                throw new Xunit.Sdk.XunitException($"Round {i}/40, READ side kept the save open after it had answered: {exclusiveError}. Holders: {FileHolders.Describe(roaming.State, tmp)}");
            }

            // The window's way of saving (its own writer, its own atomic replace); Flush waits for the background write and reports a failure by message.
            var submitted = writer.Submit(text, roaming.State);
            var saved = submitted.Ok ? writer.Flush(TimeSpan.FromSeconds(30)) : submitted;
            if (!saved.Ok)
            {
                throw new Xunit.Sdk.XunitException($"Round {i}/40, REPLACE side (PartySaveWriter/PartyState.WriteAtomic) failed after its own retries with {saved.ExceptionType ?? "unknown type"} (HResult {(saved.HResult is { } hr ? $"0x{hr:X8}" : "unknown")}): {saved.Message}. Holders: {FileHolders.Describe(roaming.State, tmp)}");
            }
        }

        Assert.Equal(text, File.ReadAllText(roaming.State));
        Assert.DoesNotContain(roaming.Take(), e => e.Contains(".bad-", StringComparison.Ordinal) || e.Contains(".tmp", StringComparison.Ordinal));
    }

    /// <summary>Opens the file with no sharing at all (it fails while anything holds it open); about 5 tries 20 ms apart, then the last error. Null when it opened.</summary>
    private static string? TryOpenExclusively(string path)
    {
        string? last = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                last = $"{e.GetType().FullName} (HResult 0x{e.HResult:X8}): {e.Message}";
            }

            if (attempt < 5)
            {
                Thread.Sleep(20);
            }
        }

        return last;
    }

    [Fact]
    public async Task A_replace_that_lands_while_it_is_read_is_the_windows_to_retry_and_the_reader_reports_what_it_met()
    {
        // Reading while the window replaces the save in a loop: the reader only ever answers with the whole new save or with a warning of
        // "could not be read just now", never with a half-read save and never with an exception.
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        var text = NormalSave();
        var reader = roaming.Reader();
        using var stop = new CancellationTokenSource();
        var shown = 0;
        var reading = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var view = await reader.ReadAsync(CancellationToken.None);
                if (view.Readable)
                {
                    Assert.Equal(2, view.Story!.Chapter);
                    Interlocked.Increment(ref shown);
                }
                else
                {
                    Assert.Single(view.Warnings);
                    Assert.Contains(view.Warnings[0].Code, new[] { "party_locked", "party_access_denied", "party_read_failed" });
                }
            }
        });

        var replaced = 0;
        for (var i = 0; i < 60; i++)
        {
            var tmp = roaming.State + ".tmp";
            File.WriteAllText(tmp, text);
            try
            {
                File.Move(tmp, roaming.State, overwrite: true);
                replaced++;
            }
            catch (UnauthorizedAccessException)
            {
                // The window's own Save swallows exactly this and tries again at its next autosave.
            }
        }

        stop.Cancel();
        await reading.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(shown > 0);
        Assert.True(replaced > 0);
        Assert.Equal(text, File.ReadAllText(roaming.State));
    }

    // ---- saves that cannot be shown: warnings, never an error, and never moved -----------------------------------------------

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    public async Task A_broken_save_is_a_warning_and_is_not_set_aside_or_copied(string text)
    {
        using var roaming = new Roaming();
        roaming.WriteState(text);
        var before = roaming.Take();
        var result = await McpRun.PartyToolAsync(roaming.Reader());
        var data = Data(result);

        Assert.True((bool)data["exists"]!);
        Assert.False((bool)data["readable"]!);
        Assert.Equal(["party_unreadable"], Codes(data));
        Assert.Null(data["parts"]);
        Assert.Null(data["story"]);
        Assert.Contains("never moves it", (string)data["warnings"]![0]!["message"]!, StringComparison.Ordinal);
        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
        Assert.Equal(text, File.ReadAllText(roaming.State));
    }

    [Fact]
    public void The_window_loading_the_same_broken_save_does_set_it_aside_which_is_what_the_tool_must_never_do()
    {
        // The sensitivity of the proofs above: the window's own load moves a broken save aside (to state.json.bad-...), so "no .bad- file"
        // in the other tests means something.
        using var roaming = new Roaming();
        roaming.WriteState("{ this is not json");
        _ = PartyState.Load(roaming.Paths.DestinationDir);
        Assert.Contains(roaming.Take(), e => e.Contains(".bad-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_save_in_use_by_another_process_is_a_locked_warning_and_not_an_error()
    {
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        var before = roaming.Take();
        JsonNode data;
        using (new FileStream(roaming.State, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            data = Data(await McpRun.PartyToolAsync(roaming.Reader()));
        }

        Assert.True((bool)data["exists"]!);
        Assert.False((bool)data["readable"]!);
        Assert.Equal(["party_locked"], Codes(data));
        Assert.Null(data["parts"]);
        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);

        // Once it is let go, the same save is shown.
        Assert.True((bool)(await AskAsync(roaming))["readable"]!);
    }

    [Fact]
    public async Task A_save_of_a_newer_format_is_reported_and_nothing_of_it_is_shown()
    {
        using var roaming = new Roaming();
        var state = PartyState.FromJson(NormalSave());
        state.SaveVersion = 99;
        roaming.WriteState(state.ToJson());
        var before = roaming.Take();
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.True((bool)data["exists"]!);
        Assert.False((bool)data["readable"]!);
        Assert.Equal(["party_future_format"], Codes(data));
        Assert.Null(data["parts"]);
        Assert.Null(data["story"]);
        Assert.Null(data["adventure"]);
        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
    }

    [Fact]
    public async Task A_save_with_one_unreadable_field_shows_the_rest_with_a_partly_unreadable_warning()
    {
        using var roaming = new Roaming();
        roaming.WriteState("{\"SaveVersion\":1,\"Chapter\":2,\"Scene\":1,\"Experience\":{\"cpu#0\":500},\"Adventure\":\"not an adventure\"}");
        var before = roaming.Take();
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.True((bool)data["exists"]!);
        Assert.True((bool)data["readable"]!);
        Assert.Equal(["party_partly_unreadable"], Codes(data));
        Assert.Equal(2, (int)data["story"]!["chapter"]!);
        Assert.Equal("cpu#0", (string)data["parts"]![0]!["id"]!);
        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
    }

    [Fact]
    public async Task A_file_too_large_to_be_a_save_is_not_read_and_not_touched()
    {
        using var roaming = new Roaming();
        Directory.CreateDirectory(roaming.Paths.DestinationDir);
        await File.WriteAllBytesAsync(roaming.State, new byte[PartyViewReader.MaxBytes + 1]);
        var before = roaming.Take();
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.True((bool)data["exists"]!);
        Assert.False((bool)data["readable"]!);
        Assert.Equal(["party_unreadable"], Codes(data));
        Assert.Contains("too large", (string)data["warnings"]![0]!["message"]!, StringComparison.Ordinal);
        AssertUntouched(before, roaming);
    }

    [Fact]
    public async Task A_hand_edited_save_with_numbers_no_level_can_be_made_of_is_still_answered()
    {
        using var roaming = new Roaming();
        roaming.WriteState("{\"SaveVersion\":1,\"Experience\":{\"cpu#0\":-5,\"gpu#0\":1e300},\"Adventure\":{\"Hp\":-9,\"Gold\":-4,\"Depth\":9999}}");
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.True((bool)data["readable"]!);
        Assert.Equal(1, (int)data["parts"]![0]!["level"]!);
        Assert.InRange((int)data["parts"]![1]!["level"]!, 1, 100000);
        Assert.Equal(0, (long)data["adventure"]!["gold"]!);
        Assert.Equal(32, (int)data["adventure"]!["depth"]!);
        Assert.Contains("party_partly_unreadable", Codes(data)); // brought into range, and said so
    }

    // ---- what the game does not have, and what is out of range ----------------------------------------------------------------------

    [Fact]
    public async Task Part_keys_and_destinations_the_game_does_not_have_are_left_out_and_nothing_of_their_text_is_returned()
    {
        using var roaming = new Roaming();
        roaming.WriteState("""
            {"SaveVersion":1,"Chapter":1,"Scene":1,"Journey":3,
             "Experience":{"cpu#0":500,"C:\\Users\\zz_owner\\secret.txt":9,"gpu#x":3,"ram#0":1,"zz_host-PC#1":2},
             "Log":["zz_owner wrote C:\\Users\\zz_owner\\Desktop\\a.txt"],
             "Adventure":{"Town":1,"Place":"C:\\Users\\zz_owner\\Desktop","LastPlace":"zz_owner","Inventory":["C:\\Users\\zz_owner\\item"],
                          "Equipped":{"NVIDIA zz_gpu_4090#0":["a","b","c"]}}}
            """);
        var before = roaming.Take();
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.True((bool)data["readable"]!);
        Assert.Equal(["cpu#0"], data["parts"]!.AsArray().Select(p => (string)p!["id"]!).ToArray());
        Assert.Null(data["adventure"]!["destination"]);
        Assert.All(Codes(data), c => Assert.Equal("party_partly_unreadable", c));
        Assert.NotEmpty(Codes(data));
        // the values and names that come back, decoded: nothing of the save's own text, whatever it held
        var texts = Texts(data).ToList();
        foreach (var leak in new[] { "zz_owner", "zz_host", "zz_gpu", "secret.txt", "Desktop", roaming.Root })
        {
            Assert.DoesNotContain(texts, t => t.Contains(leak, StringComparison.OrdinalIgnoreCase));
        }

        AssertNoPath(data, roaming);
        AssertUntouched(before, roaming);
    }

    [Fact]
    public async Task A_destination_that_belongs_to_another_town_is_left_out()
    {
        using var roaming = new Roaming();
        roaming.WriteState("{\"SaveVersion\":1,\"Adventure\":{\"Town\":0,\"Place\":\"scorched-sand\"}}");
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.Null(data["adventure"]!["destination"]);
        Assert.Equal(["party_partly_unreadable"], Codes(data));
    }

    [Theory]
    [InlineData("\"Mode\":\"Ship\"")]
    [InlineData("\"Phase\":99")]
    [InlineData("\"Town\":99999")]
    [InlineData("\"Town\":-1")]
    [InlineData("\"Gold\":-1")]
    [InlineData("\"Gold\":100000")]
    [InlineData("\"Loot\":-3")]
    [InlineData("\"Depth\":33")]
    [InlineData("\"Planned\":-1")]
    [InlineData("\"Wins\":-1")]
    [InlineData("\"Hp\":2")]
    public async Task An_unknown_name_or_an_out_of_range_adventure_value_is_reported_and_not_changed_silently(string field)
    {
        using var roaming = new Roaming();
        roaming.WriteState("{\"SaveVersion\":1,\"Adventure\":{" + field + "}}");
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.True((bool)data["readable"]!);
        Assert.Contains("party_partly_unreadable", Codes(data));
        Assert.NotNull(data["adventure"]);
    }

    [Fact]
    public async Task An_adventure_inside_the_games_ranges_has_no_warning()
    {
        using var roaming = new Roaming();
        roaming.WriteState("{\"SaveVersion\":1,\"Chapter\":0,\"Scene\":0,\"Adventure\":{\"Mode\":\"Back\",\"Phase\":\"Depart\",\"Town\":0,\"Gold\":99999,\"Depth\":32,\"Planned\":0,\"Hp\":1,\"Fatigue\":0,\"Loot\":0,\"Wins\":0}}");
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.Empty(Codes(data));
        Assert.Equal("back", (string)data["adventure"]!["mode"]!);
    }

    [Fact]
    public async Task The_saved_time_is_the_write_time_of_the_file_that_was_read()
    {
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        File.SetLastWriteTimeUtc(roaming.State, new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var data = Data(await McpRun.PartyToolAsync(roaming.Reader()));

        Assert.Equal("2025-01-02T03:04:05Z", (string)data["savedAt"]!);
    }

    // ---- the tool as a client sees it ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_tool_takes_no_arguments_and_a_call_with_one_is_refused_before_anything_is_read()
    {
        var view = new CountingView(new PartyViewResult(false, false, null, [], null, null, []));
        var result = await McpRun.PartyToolAsync(view, "{\"x\":1}");

        Assert.True((bool)result["isError"]!);
        Assert.Contains("unknown argument", (string)result["content"]![0]!["text"]!, StringComparison.Ordinal);
        Assert.Equal(0, view.Reads);

        var plain = await McpRun.PartyToolAsync(view);
        Assert.False((bool)plain["isError"]!);
        Assert.Equal(1, view.Reads);
    }

    [Fact]
    public async Task The_list_describes_it_as_read_only_with_an_empty_closed_schema()
    {
        using var services = McpRun.Services();
        var messages = await McpRun.RunWithPartyAsync(new NoPartyView(), services.Insights, services.Redactor, McpRun.Initialize, McpRun.Request("t", "tools/list"));
        var tool = McpRun.Reply(messages, "t")["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "get_parts_life")!;

        Assert.False(tool["inputSchema"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Empty(tool["inputSchema"]!["properties"]?.AsObject() ?? []);
        Assert.True((bool)tool["annotations"]!["readOnlyHint"]!);
        Assert.False((bool)tool["annotations"]!["destructiveHint"]!);
        var description = (string)tool["description"]!;
        Assert.Contains("never changes the save", description, StringComparison.Ordinal);
        Assert.DoesNotContain(":\\", description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_takes_no_observation_so_it_is_answered_while_another_tool_is_observing()
    {
        using var services = McpRun.Services();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var stub = new StubInsights(services.Insights)
        {
            OnList = async (query, ct) =>
            {
                started.SetResult();
                await release.Task.WaitAsync(ct);
                return Samples.List(Samples.Process(1, "a.exe"));
            },
        };
        var view = new CountingView(new PartyViewResult(false, false, null, [], null, null, []));
        var input = new LiveInput();
        var sink = new LineSink();
        var run = new McpServer(stub, services.Redactor, "9.9.9", McpRun.EmptyHistory(), TimeSpan.FromSeconds(45), historyRedactor: null, partyView: view)
            .RunAsync(input, sink, CancellationToken.None);
        input.Send(McpRun.Initialize);
        input.Send(McpRun.Call("slow", "list_processes"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        input.Send(McpRun.Call("life", "get_parts_life"));
        await sink.WaitForLinesAsync(2);

        var life = McpRun.Reply(sink.Messages, "life")["result"]!;
        Assert.False((bool)life["isError"]!);
        Assert.False((bool)life["structuredContent"]!["exists"]!);
        Assert.Equal(1, view.Reads);

        release.SetResult();
        await sink.WaitForLinesAsync(3);
        input.Finish();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task A_fault_of_the_view_is_an_error_of_the_call_and_not_a_crash_of_the_server()
    {
        using var services = McpRun.Services();
        var broken = new ThrowingView();
        var messages = await McpRun.RunWithPartyAsync(
            broken,
            services.Insights,
            services.Redactor,
            McpRun.Initialize,
            McpRun.Call("life", "get_parts_life"),
            McpRun.Call("hw", "get_hardware"));

        Assert.True((bool)McpRun.Reply(messages, "life")["result"]!["isError"]!);
        Assert.False((bool)McpRun.Reply(messages, "hw")["result"]!["isError"]!);
    }

    private sealed class ThrowingView : IReadOnlyPartyView
    {
        public Task<PartyViewResult> ReadAsync(CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    // ---- the wiring the real exe uses ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_mcp_command_answers_from_the_folder_the_environment_names_and_not_from_the_real_one()
    {
        using var roaming = new Roaming();
        roaming.WriteState(NormalSave());
        var before = roaming.Take();
        var input = new StringReader(string.Join("\n", McpRun.Initialize, McpRun.Initialized, McpRun.Call("life", "get_parts_life")) + "\n");
        var output = new StringWriter();
        var env = new CliEnvironment(
            input,
            output,
            new StringWriter(),
            o => CliRun.Services(o),
            Checks: new CliChecks(roaming.Root, LegacyDirectory: null),
            PartyRoamingRoot: roaming.Root);

        var exit = await CliApp.RunAsync(["mcp"], env).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, exit);
        var messages = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();
        var data = Data(McpRun.Reply(messages, "life")["result"]!);
        Assert.True((bool)data["readable"]!);
        Assert.Equal(5, (int)data["parts"]![0]!["level"]!);
        AssertUntouched(before, roaming);
    }
}

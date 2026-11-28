using System.IO;
using System.Text;
using System.Text.Json;
using PcMieru.Party.Adventure;
using PcMieru.Party.Game;
using PcMieru.Party.Import;

namespace PcMieru.Party.View;

/// <summary>
/// The codes of a save that cannot be shown as it is, in the tone of the check history's (<c>history_*</c>): the code names the reason, the
/// message says what to do. A broken, locked or future-format save is a warning, never an error of the tool.
/// </summary>
public static class PartyViewWarningCodes
{
    /// <summary>The text is not a Parts Life save (broken JSON, not an object). The file is left where it is.</summary>
    public const string Unreadable = "party_unreadable";

    /// <summary>Some fields could not be read and were left out; the rest is shown. The file is left as it is.</summary>
    public const string PartlyUnreadable = "party_partly_unreadable";

    /// <summary>A newer version wrote it (a higher save version). Nothing of it is shown; the file is left as it is.</summary>
    public const string FutureFormat = "party_future_format";

    /// <summary>Another process holds the file (a sharing or lock violation). Try again later.</summary>
    public const string Locked = "party_locked";

    /// <summary>The permission to read the file is missing.</summary>
    public const string AccessDenied = "party_access_denied";

    /// <summary>Any other failure while reading the file, or a fault of the reader itself.</summary>
    public const string ReadFailed = "party_read_failed";
}

public sealed record PartyViewWarning(string Code, string Message);

/// <summary>One part of the PC and its level. <paramref name="Id"/> is the key the game uses (<c>cpu#0</c>, <c>gpu#1</c>); <paramref name="Kind"/> is the part before the <c>#</c>.</summary>
public sealed record PartyPartView(string Id, string Kind, int Level, double ProgressToNextLevel);

/// <summary>How far the story has gone: the chapter (0 is the prologue), the scene in it, and the journey that moves it.</summary>
public sealed record PartyStoryView(int Chapter, int Scene, double Journey);

/// <summary>The adventure as the window shows it. Names are the ones of the save in lower case (<c>town</c>, <c>out</c>, <c>back</c>).</summary>
public sealed record PartyAdventureView(
    string Mode,
    string Phase,
    int Town,
    string? Destination,
    int Depth,
    int PlannedDepth,
    double Hp,
    double Fatigue,
    long Gold,
    int Loot,
    int InventoryCount,
    int Expeditions,
    int Returns,
    int Wins,
    int Losses);

/// <summary>
/// What the Parts Life save says, for reading only. When <see cref="Exists"/> is false there is no save (the window has not been opened yet).
/// When it is true but <see cref="Story"/> is null the save could not be shown: <see cref="Warnings"/> says why.
/// </summary>
public sealed record PartyViewResult(
    bool Exists,
    bool OldAppSaveNotCarriedOver,
    DateTime? SavedAtUtc,
    IReadOnlyList<PartyPartView> Parts,
    PartyStoryView? Story,
    PartyAdventureView? Adventure,
    IReadOnlyList<PartyViewWarning> Warnings)
{
    public bool Readable => Story is not null;
}

/// <summary>What may be asked about the Parts Life save: a read and nothing else. The MCP server is given this and no other way to the save.</summary>
public interface IReadOnlyPartyView
{
    Task<PartyViewResult> ReadAsync(CancellationToken ct);
}

/// <summary>
/// Reads the Parts Life save the way a person looking over the window's shoulder would see it, **without touching it**.
/// <see cref="PartyState.Load(string, string?)"/> is not used on purpose: it can move a bad file aside, copy it, and migrate it for writing.
/// This reads the whole file into memory and lets go of the handle at once (it asks for no exclusive share and shares Delete, so it never refuses
/// another opener and never blocks the window's replace-on-save, which renames with POSIX semantics: <see cref="PartyState.WriteAtomic"/>),
/// then decodes and parses the bytes in memory. The last-saved time is read from that same handle, so it belongs to the bytes that were read.
/// It never writes, renames, deletes, creates a folder or takes a mutex. The old app's save is only asked about (does the file exist), never opened.
/// What is shown is held to what the game has: part keys of the game's formats, chapters and scenes of the story, towns and destinations of
/// the adventure book (both embedded in this assembly, the same files the window reads). Anything else is left out or brought into range
/// and reported as <see cref="PartyViewWarningCodes.PartlyUnreadable"/>; nothing of the save's free text reaches the answer.
/// </summary>
public sealed class PartyViewReader(ImportPaths paths) : IReadOnlyPartyView
{
    /// <summary>A real save is a few kilobytes; a file this large is not one and is not read into memory.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    private const int Attempts = 3;
    private const int MaxDepth = 32;
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(100);

    public static PartyViewReader ForCurrentUser() => new(ImportPaths.ForCurrentUser());

    public async Task<PartyViewResult> ReadAsync(CancellationToken ct)
    {
        var read = await TryReadAsync(paths.Destination, ct).ConfigureAwait(false);
        if (read.Outcome == Outcome.Missing)
        {
            // Only "the destination is not there" can mean the old save has not been carried over (the window's first start looks the same way).
            var oldWaiting = paths.Candidates.Any(c => File.Exists(c.Path));
            return new PartyViewResult(false, oldWaiting, null, [], null, null, []);
        }

        var saved = read.SavedAtUtc;
        switch (read.Outcome)
        {
            case Outcome.Locked:
                return Unshown(saved, PartyViewWarningCodes.Locked, "the save is in use by another process; try again later");
            case Outcome.AccessDenied:
                return Unshown(saved, PartyViewWarningCodes.AccessDenied, "access to the save is denied");
            case Outcome.TooLarge:
                return Unshown(saved, PartyViewWarningCodes.Unreadable, "the file is too large to be a Parts Life save; it was not read and was left where it is");
            case Outcome.Failed:
                return Unshown(saved, PartyViewWarningCodes.ReadFailed, "reading the save failed; try again later");
        }

        string text;
        PartyState state;
        bool repaired;
        try
        {
            text = Decode(read.Bytes);
            state = PartyState.FromJson(text, out repaired);
        }
        catch (Exception e) when (LenientJson.IsReadError(e))
        {
            return Unshown(saved, PartyViewWarningCodes.Unreadable, "the save is damaged; the Parts Life window sets it aside when it starts and begins again (this tool never moves it)");
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            return Unshown(saved, PartyViewWarningCodes.ReadFailed, "the save could not be read now (" + e.GetType().Name + "); try again later");
        }

        if (state.SaveVersion > PartyState.CurrentVersion)
        {
            return Unshown(saved, PartyViewWarningCodes.FutureFormat, "the save was written by a newer version of PC Mieru; nothing of it is shown");
        }

        if (PartyCatalog.Get() is not { } catalog)
        {
            return Unshown(saved, PartyViewWarningCodes.ReadFailed, "the game's own tables could not be loaded, so the save cannot be checked against them");
        }

        var notes = new Notes();
        var parts = Parts(state, notes);
        var story = Story(state, catalog, notes);
        var adventure = Adventure(state, text, catalog, notes);

        var warnings = new List<PartyViewWarning>();
        if (repaired)
        {
            warnings.Add(new(PartyViewWarningCodes.PartlyUnreadable, "some fields of the save could not be read and are left out; the file was not changed"));
        }

        if (notes.Dropped)
        {
            warnings.Add(new(PartyViewWarningCodes.PartlyUnreadable, "some entries of the save are not ones the game knows (a part key or a destination) and are left out; the file was not changed"));
        }

        if (notes.Adjusted)
        {
            warnings.Add(new(PartyViewWarningCodes.PartlyUnreadable, "some values of the save are outside what the game allows and are shown as the window would show them; the file was not changed"));
        }

        return new PartyViewResult(true, false, saved, parts, story, adventure, warnings);
    }

    /// <summary>What was set aside or brought into range while the answer was made (only ever in memory).</summary>
    private sealed class Notes
    {
        public bool Dropped { get; set; }

        public bool Adjusted { get; set; }
    }

    private static PartyViewResult Unshown(DateTime? saved, string code, string message) =>
        new(true, false, saved, [], null, null, [new(code, message)]);

    /// <summary>
    /// The experience the save holds, part by part (not the roster of the board: a part with no experience yet has no entry). A key that is not
    /// one of the game's is left out. The numbers are cleaned on this private, in-memory copy of the state only.
    /// </summary>
    private static List<PartyPartView> Parts(PartyState state, Notes notes)
    {
        var parts = new List<PartyPartView>();
        foreach (var (id, raw) in state.Experience.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
        {
            if (!TryKind(id, out var kind))
            {
                notes.Dropped = true;
                continue;
            }

            // A save edited by hand may hold a value no level can be made of.
            var clean = double.IsFinite(raw) && raw > 0 ? raw : 0;
            if (clean != raw)
            {
                notes.Adjusted = true;
            }

            state.Experience[id] = clean;
            parts.Add(new PartyPartView(id, kind, state.Level(id), Round(state.LevelProgress(id))));
        }

        return parts;
    }

    /// <summary>The game's key formats: cpu#N, cpu-cooler#N, gpu#N, m2/ssd/hdd with an optional #N, memory, psu (see PartyComposition).</summary>
    private static bool TryKind(string id, out string kind)
    {
        kind = "";
        var hash = id.IndexOf('#');
        var head = hash < 0 ? id : id[..hash];
        var indexed = head is "cpu" or "cpu-cooler" or "gpu";
        var optional = head is "m2" or "ssd" or "hdd";
        var single = head is "memory" or "psu";
        if (!(indexed || optional || single))
        {
            return false;
        }

        if (hash < 0)
        {
            if (indexed)
            {
                return false;
            }
        }
        else
        {
            var tail = id[(hash + 1)..];
            if (single || tail.Length is 0 or > 3 || !tail.All(char.IsAsciiDigit))
            {
                return false;
            }
        }

        kind = head;
        return true;
    }

    /// <summary>The chapter and the scene are held to the story's own table, the way <c>Director.CurrentChapter</c> and the scene counter hold them.</summary>
    private static PartyStoryView Story(PartyState state, PartyCatalog catalog, Notes notes)
    {
        var chapters = catalog.Story.Chapters;
        var chapter = Math.Clamp(state.Chapter, 0, Math.Max(0, chapters.Count - 1));
        var scene = Math.Clamp(state.Scene, 0, Math.Max(0, chapters[chapter].Scenes.Count - 1));
        var journey = double.IsFinite(state.Journey) && state.Journey >= 0 ? state.Journey : 0;
        if (chapter != state.Chapter || scene != state.Scene || journey != state.Journey)
        {
            notes.Adjusted = true;
        }

        return new PartyStoryView(chapter, scene, Round(journey, 1));
    }

    private static PartyAdventureView? Adventure(PartyState state, string text, PartyCatalog catalog, Notes notes)
    {
        if (state.Adventure is not { } a)
        {
            return null;
        }

        var towns = catalog.Book.Towns;
        if (RawAdventureOutOfRange(text, towns.Count))
        {
            notes.Adjusted = true;
        }

        a.Sanitize(towns.Count); // in memory only: the town is held to the book's, the numbers to the game's ranges (the window does the same)
        string? destination = null;
        if (a.Place.Length > 0)
        {
            // The destination must be one of the current town's own (the window looks it up the same way); its id is a fixed name of the game.
            destination = towns[a.Town].Places.FirstOrDefault(p => p.Id == a.Place)?.Id;
            if (destination is null)
            {
                notes.Dropped = true;
            }
        }

        return new PartyAdventureView(
            a.Mode.ToString().ToLowerInvariant(),
            a.Phase.ToString().ToLowerInvariant(),
            a.Town,
            destination,
            a.Depth,
            a.Planned,
            Round(a.Hp),
            Round(a.Fatigue),
            a.Gold,
            a.Loot,
            a.Inventory.Count,
            Math.Max(0, a.Expeditions),
            Math.Max(0, a.Returns),
            Math.Max(0, a.Wins),
            Math.Max(0, a.Losses));
    }

    /// <summary>
    /// True when the text itself holds an adventure value the game would silently change on reading: a mode or phase it has no name for,
    /// a town outside the book, gold outside 0..cap, a negative count, a depth beyond the game's, a health or tiredness outside 0..1.
    /// (The tolerant reading and the sanitising hide all of these, so they are looked at in the text.)
    /// </summary>
    private static bool RawAdventureOutOfRange(string text, int townCount)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var top in doc.RootElement.EnumerateObject())
            {
                if (!string.Equals(top.Name, "adventure", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (top.Value.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                foreach (var p in top.Value.EnumerateObject())
                {
                    var ok = p.Name.ToLowerInvariant() switch
                    {
                        "mode" => NameDefined<AdventureMode>(p.Value),
                        "phase" => NameDefined<TownPhase>(p.Value),
                        "town" => InRange(p.Value, 0, Math.Max(0, townCount - 1)),
                        "gold" => InRange(p.Value, 0, AdventureEngine.GoldCap),
                        "loot" or "expeditions" or "returns" or "wins" or "losses" => InRange(p.Value, 0, int.MaxValue),
                        "depth" or "planned" => InRange(p.Value, 0, MaxDepth),
                        "hp" or "fatigue" => p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var d) && d >= 0 && d <= 1,
                        _ => true,
                    };
                    if (!ok)
                    {
                        return true;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // FromJson read it, so a text this reader cannot parse the strict way is one it was lenient with: nothing more to say here.
        }

        return false;
    }

    private static bool NameDefined<T>(JsonElement v) where T : struct, Enum
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String:
                return Enum.TryParse<T>(v.GetString(), ignoreCase: true, out var named) && Enum.IsDefined(named);
            case JsonValueKind.Number:
                return v.TryGetInt32(out var n) && Enum.IsDefined(typeof(T), n);
            default:
                return false;
        }
    }

    private static bool InRange(JsonElement v, long min, long max) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n >= min && n <= max;

    private static double Round(double value, int digits = 2) =>
        double.IsFinite(value) ? Math.Round(value, digits, MidpointRounding.AwayFromZero) : 0;

    private enum Outcome { Read, Missing, Locked, AccessDenied, TooLarge, Failed }

    private readonly record struct ReadResult(Outcome Outcome, byte[] Bytes, DateTime? SavedAtUtc);

    /// <summary>UTF-8 (a byte order mark of another encoding is honoured), decoded after the handle is closed.</summary>
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>The last-write time of the file this handle is open on (so it is the time of the bytes read from it). Any failure is "unknown", never an error.</summary>
    private static DateTime? SavedAtUtc(FileStream stream)
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            return time.Year < 1990 ? null : time;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>"Missing" is only a FileNotFound / DirectoryNotFound from the open itself (File.Exists is false for a place that is just not open now).</summary>
    private static async Task<ReadResult> TryReadAsync(string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // The handle lives only for the read of the bytes: it is closed before anything is decoded or parsed.
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                var saved = SavedAtUtc(stream);
                var length = stream.Length;
                if (length > MaxBytes)
                {
                    return new ReadResult(Outcome.TooLarge, [], saved);
                }

                var buffer = new byte[(int)length];
                var got = 0;
                while (got < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(got), ct).ConfigureAwait(false);
                    if (n == 0)
                    {
                        break;
                    }

                    got += n;
                }

                return new ReadResult(Outcome.Read, got == buffer.Length ? buffer : buffer[..got], saved);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return new ReadResult(Outcome.Missing, [], null);
            }
            catch (UnauthorizedAccessException)
            {
                return new ReadResult(Outcome.AccessDenied, [], null);
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33)
            {
                // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: a virus scanner may hold a file for an instant, so look again a little later.
                if (attempt >= Attempts)
                {
                    return new ReadResult(Outcome.Locked, [], null);
                }

                await Task.Delay(Wait, ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return new ReadResult(Outcome.Failed, [], null);
            }
        }
    }
}

using System.IO;
using System.Text;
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
/// then decodes and parses the bytes in memory. It never writes, renames, deletes, creates a folder or takes a mutex.
/// The old app's save is only asked about (does the file exist), never opened.
/// </summary>
public sealed class PartyViewReader(ImportPaths paths) : IReadOnlyPartyView
{
    /// <summary>A real save is a few kilobytes; a file this large is not one and is not read into memory.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    private const int Attempts = 3;
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(100);

    public static PartyViewReader ForCurrentUser() => new(ImportPaths.ForCurrentUser());

    public async Task<PartyViewResult> ReadAsync(CancellationToken ct)
    {
        var (outcome, bytes) = await TryReadAsync(paths.Destination, ct).ConfigureAwait(false);
        if (outcome == Outcome.Missing)
        {
            // Only "the destination is not there" can mean the old save has not been carried over (the window's first start looks the same way).
            var oldWaiting = paths.Candidates.Any(c => File.Exists(c.Path));
            return new PartyViewResult(false, oldWaiting, null, [], null, null, []);
        }

        var saved = SavedAtUtc(paths.Destination);
        switch (outcome)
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

        PartyState state;
        bool repaired;
        try
        {
            state = PartyState.FromJson(Decode(bytes), out repaired);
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

        IReadOnlyList<PartyViewWarning> warnings = repaired
            ? [new(PartyViewWarningCodes.PartlyUnreadable, "some fields of the save could not be read and are left out; the file was not changed")]
            : [];
        return new PartyViewResult(true, false, saved, Parts(state), Story(state), Adventure(state), warnings);
    }

    private static PartyViewResult Unshown(DateTime? saved, string code, string message) =>
        new(true, false, saved, [], null, null, [new(code, message)]);

    private static List<PartyPartView> Parts(PartyState state)
    {
        var parts = new List<PartyPartView>();
        foreach (var (id, raw) in state.Experience.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
        {
            // Work on a clean copy of the number: a save edited by hand may hold a value no level can be made of.
            state.Experience[id] = double.IsFinite(raw) && raw > 0 ? raw : 0;
            var hash = id.IndexOf('#');
            parts.Add(new PartyPartView(id, hash < 0 ? id : id[..hash], state.Level(id), Round(state.LevelProgress(id))));
        }

        return parts;
    }

    private static PartyStoryView Story(PartyState state) =>
        new(Math.Max(0, state.Chapter), Math.Max(0, state.Scene), Round(state.Journey, 1));

    private static PartyAdventureView? Adventure(PartyState state)
    {
        if (state.Adventure is not { } a)
        {
            return null;
        }

        a.Sanitize(int.MaxValue); // in memory only: keeps a hand-edited number from breaking the answer
        return new PartyAdventureView(
            a.Mode.ToString().ToLowerInvariant(),
            a.Phase.ToString().ToLowerInvariant(),
            a.Town,
            a.Place.Length > 0 ? a.Place : null,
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

    private static double Round(double value, int digits = 2) =>
        double.IsFinite(value) ? Math.Round(value, digits, MidpointRounding.AwayFromZero) : 0;

    private static DateTime? SavedAtUtc(string path)
    {
        var time = File.GetLastWriteTimeUtc(path);
        return time.Year < 1990 ? null : time;
    }

    private enum Outcome { Read, Missing, Locked, AccessDenied, TooLarge, Failed }

    /// <summary>UTF-8 (a byte order mark of another encoding is honoured), decoded after the handle is closed.</summary>
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>"Missing" is only a FileNotFound / DirectoryNotFound from the open itself (File.Exists is false for a place that is just not open now).</summary>
    private static async Task<(Outcome, byte[])> TryReadAsync(string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // The handle lives only for the read of the bytes: it is closed before anything is decoded or parsed.
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                var length = stream.Length;
                if (length > MaxBytes)
                {
                    return (Outcome.TooLarge, []);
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

                return (Outcome.Read, got == buffer.Length ? buffer : buffer[..got]);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return (Outcome.Missing, []);
            }
            catch (UnauthorizedAccessException)
            {
                return (Outcome.AccessDenied, []);
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33)
            {
                // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: a virus scanner may hold a file for an instant, so look again a little later.
                if (attempt >= Attempts)
                {
                    return (Outcome.Locked, []);
                }

                await Task.Delay(Wait, ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return (Outcome.Failed, []);
            }
        }
    }
}

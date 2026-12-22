using System.Globalization;

namespace PcMieru.Checks;

/// <summary>
/// How a file of a history folder is committed and moved aside. The check history (<see cref="CheckHistoryStore"/>) and the monthly
/// record of this PC (<see cref="KarteStore"/>) share it, so there is one atomic write in the app and not two. It knows names and bytes only,
/// never what is in them.
/// </summary>
internal sealed class HistoryFileWriter(string root, CheckHistoryStoreOptions options)
{
    private const int MaxNameAttempts = 64;

    private readonly string _root = root;
    private readonly CheckHistoryStoreOptions _options = options;

    /// <summary>
    /// Writes the bytes to a unique .tmp file in the folder (created when it is missing), flushes, closes, and renames to
    /// <paramref name="finalName"/> without replacing. Nothing is thrown except <see cref="OutOfMemoryException"/>.
    /// </summary>
    public CheckSaveState Commit(string finalName, byte[] bytes)
    {
        var files = _options.Files;
        var finalPath = Path.Combine(_root, finalName);
        string? tempPath = null;
        var renaming = false;
        try
        {
            files.CreateDirectory(_root);
            if (files.Exists(finalPath))
            {
                return CheckSaveState.Failed(CheckSaveFailureCodes.AlreadyExists, "A file with this name is already in the history.");
            }

            var (file, path) = CreateTemp(finalName);
            tempPath = path;
            using (file)
            {
                file.Write(bytes);
                file.FlushToDisk();
            }

            renaming = true;
            MoveDurably(tempPath, finalPath);
            tempPath = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var finalExists = renaming && SafeExists(finalPath);
            RemoveOwnTemp(tempPath);
            return Failure(ex, finalExists);
        }

        return CheckSaveState.Saved(finalName);
    }

    // The final move: write-through, no replacing (the file system's Move). A sharing violation (32) or an access denied (5) is
    // retried with the short waits of MoveRetryDelays; anything else, and the last failure, goes to the caller.
    public void MoveDurably(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                _options.Files.Move(source, destination);
                return;
            }
            catch (Exception ex) when (attempt < CheckHistoryStore.MoveRetryDelays.Length && CheckHistoryStore.IsTransientMoveFailure(ex))
            {
                _options.Sleep(CheckHistoryStore.MoveRetryDelays[attempt]);
            }
        }
    }

    // CreateNew with a unique name. A name that is taken (a collision of pid and nonce) is retried with a new nonce; the file
    // that was there is not touched. Any other failure is the caller's failure.
    private (ICheckHistoryNewFile File, string Path) CreateTemp(string finalName)
    {
        for (var attempt = 0; ; attempt++)
        {
            var path = Path.Combine(_root, CheckHistoryNames.TempName(finalName, _options.ProcessId, _options.Nonce()));
            try
            {
                return (_options.Files.CreateNew(path), path);
            }
            catch (IOException) when (attempt < MaxNameAttempts && SafeExists(path))
            {
                // Taken: another writer's file (or a leftover). Try another nonce.
            }
        }
    }

    // Only our own .tmp, by the exact path we just made. The committed file is never a candidate here.
    private void RemoveOwnTemp(string? tempPath)
    {
        if (tempPath is null)
        {
            return;
        }

        try
        {
            _options.Files.Delete(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind: CleanStaleTemps removes (or promotes) it once it is old enough.
        }
    }

    public bool SafeExists(string path)
    {
        try
        {
            return _options.Files.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string Describe(Exception ex) => string.Create(CultureInfo.InvariantCulture, $"{ex.GetType().Name} 0x{ex.HResult:X8}");

    private static CheckSaveState Failure(Exception ex, bool finalExists)
    {
        var detail = Describe(ex);
        return ex switch
        {
            UnauthorizedAccessException => CheckSaveState.Failed(CheckSaveFailureCodes.AccessDenied, detail),
            IOException io when CheckHistoryStore.IsDiskFull(io) => CheckSaveState.Failed(CheckSaveFailureCodes.DiskFull, detail),
            IOException when finalExists => CheckSaveState.Failed(CheckSaveFailureCodes.AlreadyExists, "A file with this name is already in the history."),
            _ => CheckSaveState.Failed(CheckSaveFailureCodes.IoError, detail),
        };
    }

    /// <summary>
    /// Moves a corrupt file aside as <c>name.bad-&lt;UTC&gt;</c> (then <c>-1</c>, <c>-2</c> ... when that name is taken) and never
    /// replaces anything: the destination must not exist (checked, and the rename itself refuses to overwrite). A file that is already gone
    /// is not a problem. When the rename fails the file stays exactly as it was, and nothing here writes to it.
    /// </summary>
    public QuarantineResult Quarantine(string name)
    {
        var files = _options.Files;
        var source = Path.Combine(_root, name);
        for (var attempt = 0; attempt < MaxNameAttempts; attempt++)
        {
            var badName = CheckHistoryNames.BadName(name, _options.Time.GetUtcNow(), attempt);
            var destination = Path.Combine(_root, badName);
            try
            {
                if (files.Exists(destination))
                {
                    continue;
                }

                files.Move(source, destination);
                return QuarantineResult.Moved(badName);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return QuarantineResult.Vanished;
            }
            catch (IOException) when (SafeExists(destination))
            {
                // Someone took the name between the check and the rename. Next name.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return QuarantineResult.Failed;
            }
        }

        return QuarantineResult.Failed;
    }
}

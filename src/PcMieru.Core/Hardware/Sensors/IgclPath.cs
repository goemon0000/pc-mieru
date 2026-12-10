namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// The one place ControlLib.dll may be loaded from: the Windows system directory, by the full path, as the vendor-shipped library. Intel's own
/// wrapper (Source/cApiWrapper.cpp in the pinned header repository) loads it the same way (LoadLibraryExW with LOAD_LIBRARY_SEARCH_SYSTEM32);
/// the driver store is NOT a second place here, because which driver-store folder belongs to the running driver cannot be told from the folder
/// name alone. A path that is not exactly that one, however it is spelled (relative, the app's folder, the current folder, PATH-style, a UNC
/// or device path, ".." segments, an alternate separator, a trailing dot or space), is refused before anything is loaded.
/// </summary>
internal static class IgclPath
{
    /// <summary>The path this app loads: the system directory plus ControlLib.dll.</summary>
    public static string Trusted(string systemDirectory) =>
        Path.Combine(systemDirectory.TrimEnd('\\'), IgclAbi.LibraryName);

    /// <summary>
    /// True only when <paramref name="path"/> is, character for character (case aside), the system directory plus the library name, and the
    /// system directory itself is a plain local absolute path ("X:\...").
    /// </summary>
    public static bool IsTrusted(string? path, string? systemDirectory, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(systemDirectory))
        {
            reason = "igcl-path-refused: no path";
            return false;
        }

        if (!IsPlainLocalDirectory(systemDirectory))
        {
            reason = "igcl-path-refused: the system directory is not a plain local absolute path";
            return false;
        }

        if (!string.Equals(path, Trusted(systemDirectory), StringComparison.OrdinalIgnoreCase))
        {
            reason = "igcl-path-refused: the library is only loaded from the Windows system directory, by its full path";
            return false;
        }

        return true;
    }

    /// <summary>
    /// The whole decision before anything is loaded: a 64-bit process, a system directory that is a plain local path, and the library really
    /// there. Anything else is a refusal that says why, and nothing is loaded. <paramref name="fileExists"/> is the only look at the disk (a
    /// test replaces it); an access error while looking is "cannot tell", not "absent".
    /// </summary>
    public static IgclGate Resolve(string? systemDirectory, Func<string, bool> fileExists, bool is64BitProcess = true)
    {
        if (!is64BitProcess)
        {
            return IgclGate.Refuse(IgclGateOutcome.Refused, "igcl-abi-unconfirmed: the IGCL layouts are pinned for a 64-bit process only");
        }

        var path = string.IsNullOrWhiteSpace(systemDirectory) ? string.Empty : Trusted(systemDirectory);
        if (!IsTrusted(path, systemDirectory, out var reason))
        {
            return IgclGate.Refuse(IgclGateOutcome.Refused, reason);
        }

        try
        {
            return fileExists(path)
                ? new IgclGate(IgclGateOutcome.Ok, path, string.Empty)
                : IgclGate.Refuse(IgclGateOutcome.Absent, "ControlLib.dll was not found (no Intel driver)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return IgclGate.Refuse(IgclGateOutcome.Refused, "ControlLib.dll could not be looked at (no permission or a disk error)");
        }
    }

    // "X:\" then segments, backslash separators only, no "." or ".." segment, no empty segment, no trailing dot or space in a segment, no ':' or other
    // path or device syntax. The Windows system directory is always of this form.
    private static bool IsPlainLocalDirectory(string directory)
    {
        var d = directory.TrimEnd('\\');
        if (d.Length < 3 || !char.IsAsciiLetter(d[0]) || d[1] != ':' || d[2] != '\\')
        {
            return false;
        }

        foreach (var segment in d[3..].Split('\\'))
        {
            if (segment.Length == 0 || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(['/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            {
                return false;
            }
        }

        return d.IndexOf('/') < 0;
    }
}

internal enum IgclGateOutcome
{
    /// <summary>The trusted library is there; <see cref="IgclGate.Path"/> may be loaded.</summary>
    Ok,

    /// <summary>No Intel driver: the file is not there. Not an error.</summary>
    Absent,

    /// <summary>The path or the process is not one the app loads from, or the file could not be looked at.</summary>
    Refused,
}

/// <summary>The answer of <see cref="IgclPath.Resolve"/>: what to load, or why nothing is.</summary>
internal sealed record IgclGate(IgclGateOutcome Outcome, string Path, string Reason)
{
    public bool Allowed => Outcome == IgclGateOutcome.Ok;

    public static IgclGate Refuse(IgclGateOutcome outcome, string reason) => new(outcome, string.Empty, reason);
}

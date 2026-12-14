using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

/// <summary>
/// "Readable when started as administrator", added to the words of a missing value, only where the code shows that administrator rights are what is missing (docs/ADMIN.md, the list marked
/// "from the code"): the per-process network meter (it asks for a UAC prompt of its own unless the process is already elevated) and the health of a disk that Windows refused for lack of rights.
/// Nothing is added when this process is elevated, and nothing is added to a reason that has no such evidence (a protected process, a location permission, a missing sensor).
/// </summary>
internal static class AdminHint
{
    /// <summary>Whether this process is elevated; a test replaces it. The real answer is the token's, read each time (a hover tip, not a hot path).</summary>
    internal static Func<bool> ElevatedProbe { get; set; } = ProcessElevation.IsElevated;

    internal static bool Elevated => ElevatedProbe();

    /// <summary>The tip with the hint on a new line; the tip itself when <paramref name="elevated"/>.</summary>
    internal static string With(string tip, bool elevated) =>
        elevated ? tip : tip + Environment.NewLine + Strings.Get("gui.admin.hint");

    /// <summary>The network meter's words: the hint goes with the states that wait for the user's permission (off, declined, failed). Starting, running and unsupported get nothing.</summary>
    internal static string ForNetMeter(string tip, NetMeterStatus status, bool elevated) =>
        status is NetMeterStatus.Off or NetMeterStatus.Declined or NetMeterStatus.Failed ? With(tip, elevated) : tip;

    /// <summary>The tip of the "some disks could not be read" notice: the hint, or nothing for an elevated process.</summary>
    internal static string ForDeniedDisk(bool elevated) => elevated ? string.Empty : Strings.Get("gui.admin.hint");

    internal static string ForNetMeter(string tip, NetMeterStatus status) => ForNetMeter(tip, status, Elevated);
}

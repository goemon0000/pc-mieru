using PcMieru.Update.Transaction;

namespace PcMieru.Gui;

/// <summary>
/// A hint about administrator rights, added to the words of a missing value, only where the code shows that administrator rights are what is at stake (docs/ADMIN.md, the list marked "from the code"):
/// the per-process network meter (it asks for a UAC prompt of its own unless the process is already elevated; elevated, that prompt goes away) and the health of a disk that Windows refused for lack of rights.
/// The words are modest: the network hint says only that the prompt would no longer appear, the disk hint says "may". Nothing is added when this process is elevated, and nothing is added to a reason that has no such evidence
/// (a protected process, a location permission, a missing sensor, a failed meter start whose cause is not known to be rights).
/// </summary>
internal static class AdminHint
{
    internal const string NetKey = "gui.admin.hint.net";
    internal const string DiskKey = "gui.admin.hint.disk";

    /// <summary>Whether this process is elevated; a test replaces it. The real answer is the token's, read each time (a hover tip, not a hot path).</summary>
    internal static Func<bool> ElevatedProbe { get; set; } = ProcessElevation.IsElevated;

    internal static bool Elevated => ElevatedProbe();

    /// <summary>The tip with the hint on a new line; the tip itself when <paramref name="elevated"/>.</summary>
    internal static string With(string tip, string hintKey, bool elevated) =>
        elevated ? tip : tip + Environment.NewLine + Strings.Get(hintKey);

    /// <summary>
    /// The network meter's words: the hint goes with the states that wait for the user's permission (off, declined), where an elevated process would simply not be asked again.
    /// Failed is not one of them (its cause is not known to be rights); starting, running and unsupported get nothing either.
    /// </summary>
    internal static string ForNetMeter(string tip, NetMeterStatus status, bool elevated) =>
        status is NetMeterStatus.Off or NetMeterStatus.Declined ? With(tip, NetKey, elevated) : tip;

    /// <summary>The tip of the "some disks could not be read" notice: the (modest) hint, or nothing for an elevated process.</summary>
    internal static string ForDeniedDisk(bool elevated) => elevated ? string.Empty : Strings.Get(DiskKey);

    internal static string ForNetMeter(string tip, NetMeterStatus status) => ForNetMeter(tip, status, Elevated);
}

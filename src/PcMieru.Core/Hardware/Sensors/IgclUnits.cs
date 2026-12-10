namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// The unit conversions of the IGCL values, each one the header's own statement (commit in <see cref="IgclAbi"/>) and nothing more. Kept apart
/// from the native calls so they are tested without Intel's driver.
/// </summary>
internal static class IgclUnits
{
    /// <summary>Two energy snapshots closer than this are not turned into a power (the counter's resolution is not documented, so a short window is noise).</summary>
    public const long MinEnergyWindowUs = 200_000;

    /// <summary>Two snapshots further apart than this are not one measurement any more (the first one is stale, for example after the detail view was closed).</summary>
    public const long MaxEnergyWindowUs = 60_000_000;

    /// <summary>
    /// ctl_power_energy_counter_t: "energy: the monotonic energy counter in microjoules", "timestamp: microsecond timestamp when energy was
    /// captured". The header's own equation: PowerWatts = (E2 - E1) / (T2 - T1), so microjoules per microsecond is watts as it stands.
    /// A counter that went backwards, a window that is too short or too long, or a timestamp that did not advance gives no value.
    /// </summary>
    public static bool TryWattsFromEnergy(ulong energy1Microjoules, ulong time1Microseconds, ulong energy2Microjoules, ulong time2Microseconds, out double watts, out string reason)
    {
        var window = CheckEnergyWindow(energy1Microjoules, time1Microseconds, energy2Microjoules, time2Microseconds);
        watts = double.NaN;
        reason = window switch
        {
            IgclEnergyWindow.Usable => string.Empty,
            IgclEnergyWindow.TimestampDidNotAdvance => "the energy counter's timestamp did not advance",
            IgclEnergyWindow.CounterWentBackwards => "the energy counter went backwards (it was reset)",
            IgclEnergyWindow.TooClose => "the two energy readings are too close together to give a power",
            _ => "the previous energy reading is too old; a new window has started",
        };
        if (window != IgclEnergyWindow.Usable)
        {
            return false;
        }

        watts = (double)(energy2Microjoules - energy1Microjoules) / (time2Microseconds - time1Microseconds);
        return true;
    }

    /// <summary>Whether two energy readings make one usable window, and if not why (the tracker keeps the old reading only for <see cref="IgclEnergyWindow.TooClose"/>).</summary>
    public static IgclEnergyWindow CheckEnergyWindow(ulong energy1Microjoules, ulong time1Microseconds, ulong energy2Microjoules, ulong time2Microseconds)
    {
        if (time2Microseconds <= time1Microseconds)
        {
            return IgclEnergyWindow.TimestampDidNotAdvance;
        }

        if (energy2Microjoules < energy1Microjoules)
        {
            return IgclEnergyWindow.CounterWentBackwards;
        }

        var window = time2Microseconds - time1Microseconds;
        if (window < (ulong)MinEnergyWindowUs)
        {
            return IgclEnergyWindow.TooClose;
        }

        return window > (ulong)MaxEnergyWindowUs ? IgclEnergyWindow.TooOld : IgclEnergyWindow.Usable;
    }

    /// <summary>ctl_power_limits_t gives limits in milliwatts. A negative number is not a limit; 0 is "none" and is not shown as 0 W.</summary>
    public static bool TryWattsFromMilliwatts(int milliwatts, out double watts)
    {
        watts = milliwatts / 1000.0;
        return milliwatts > 0;
    }

    /// <summary>ctl_freq_state_t.actual is in MHz and "a negative value indicates that this property is not known".</summary>
    public static bool TryMhz(double actual, out double mhz)
    {
        mhz = actual;
        return double.IsFinite(actual) && actual >= 0;
    }

    /// <summary>Used = size - free, for ctl_mem_state_t ("free: the free memory in bytes", "size: the total allocatable memory in bytes"). A free larger than the size is not a state.</summary>
    public static bool TryUsedBytes(ulong freeBytes, ulong sizeBytes, out long used, out long total)
    {
        used = total = 0;
        if (sizeBytes == 0 || freeBytes > sizeBytes || sizeBytes > long.MaxValue)
        {
            return false;
        }

        total = (long)sizeBytes;
        used = (long)(sizeBytes - freeBytes);
        return true;
    }

    /// <summary>ctl_mem_type_t as text. UNKNOWN (15) and anything the header does not list give null, never a guess.</summary>
    public static string? MemoryTypeName(int type) => type switch
    {
        0 => "HBM",
        1 => "DDR",
        2 => "DDR3",
        3 => "DDR4",
        4 => "DDR5",
        5 => "LPDDR",
        6 => "LPDDR3",
        7 => "LPDDR4",
        8 => "LPDDR5",
        9 => "GDDR4",
        10 => "GDDR5",
        11 => "GDDR5X",
        12 => "GDDR6",
        13 => "GDDR6X",
        14 => "GDDR7",
        _ => null,
    };

    /// <summary>A PCIe generation or width of -1 means "this property is not known" (ctl_pci_speed_t); 0 and anything above the plausible range are not a link either.</summary>
    public static bool TryLinkNumber(int value, int max, out int number)
    {
        number = value;
        return value >= 1 && value <= max;
    }
}

/// <summary>What two energy readings make together.</summary>
internal enum IgclEnergyWindow
{
    Usable,
    TimestampDidNotAdvance,
    CounterWentBackwards,
    TooClose,
    TooOld,
}

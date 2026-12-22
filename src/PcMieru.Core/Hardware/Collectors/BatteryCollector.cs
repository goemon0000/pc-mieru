using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.Core.Hardware.Collectors;

/// <summary>
/// The laptop battery: charge, capacity now against capacity when new (wear), cycles, voltage. A PC with no battery gets one Unsupported
/// value, never a row of zeros. A UPS that shows up as a battery is not a system battery and is ignored. Nothing is written to the battery.
/// </summary>
internal static class BatteryCollector
{
    private const string PowerSrc = "kernel32:GetSystemPowerStatus";

    public static Value<BatteryHardware> Collect()
    {
        try
        {
            var power = BatteryNative.ReadPowerStatus(out var error);
            if (power is null)
            {
                return Probe.FromWin32<BatteryHardware>(error, PowerSrc, "power status");
            }

            // The scan is cheap and also finds out whether a battery-class device is a UPS rather than a laptop battery.
            // A scan that fails is said to be unread, never "no battery".
            BatteryScan scan;
            try
            {
                scan = BatteryNative.ReadBatteries();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                scan = BatteryScan.Unread;
            }

            return BatteryBuilder.Build(power, scan);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Probe.FromException<BatteryHardware>(ex, PowerSrc);
        }
    }

    /// <summary>
    /// AC and battery charge/state for the sampler, once per sample: one GetSystemPowerStatus call (the same reader <see cref="Collect"/> starts
    /// from), no device scan. A failure of the call is a Failed value with the reason, never "AC off".
    /// </summary>
    public static PowerInfo ReadPower()
    {
        try
        {
            var power = BatteryNative.ReadPowerStatus(out var error);
            return BatteryBuilder.BuildPower(power, power is null ? $"GetSystemPowerStatus failed (Win32 error {error})" : null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return BatteryBuilder.BuildPower(null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}

/// <summary>The pure part of the battery collector. Unit tested with hand-made readings.</summary>
internal static class BatteryBuilder
{
    private const string PowerSrc = "kernel32:GetSystemPowerStatus";
    private const string InfoSrc = "battery-ioctl:IOCTL_BATTERY_QUERY_INFORMATION";
    private const string StatusSrc = "battery-ioctl:IOCTL_BATTERY_QUERY_STATUS";
    private const byte FlagNoBattery = 128;
    private const byte Unknown = 255;
    private const uint Online = 1;
    private const uint Discharging = 2;
    private const uint Charging = 4;
    private const uint Critical = 8;

    public static Value<BatteryHardware> Build(RawPowerStatus power, BatteryScan scan)
    {
        // A UPS can also say "system battery"; the short-term flag is what tells it apart.
        var system = scan.Batteries.Where(b => (b.Capabilities & (BatteryNative.CapSystemBattery | BatteryNative.CapShortTerm)) == BatteryNative.CapSystemBattery).ToList();
        // 128 = "no system battery"; 255 = unknown (also has bit 128 set), which proves neither a battery nor its absence.
        if (system.Count == 0 && (power.BatteryFlag & FlagNoBattery) != 0)
        {
            return Value.Unsupported<BatteryHardware>(PowerSrc,
                power.BatteryFlag != Unknown && scan.Complete ? "no battery in this PC" : "battery status not reported");
        }

        var battery = system.Count > 0 ? system[0] : null;
        var noteMany = system.Count > 1 ? $"this PC has {system.Count} batteries; this is the first" : null;
        var pack = Combine(system, scan.Complete);
        var noteTotal = system.Count > 1 ? $"this PC has {system.Count} batteries; this is the total" : null;

        Value<T> Whole<T>(Value<T> value) =>
            value.IsOk || scan.Complete || pack is null ? value : Value.Unsupported<T>(InfoSrc, "another battery device in this PC could not be read");

        var hardware = new BatteryHardware(
            power.BatteryPercent == Unknown || power.BatteryPercent > 100
                ? Value.Unsupported<int>(PowerSrc, "charge level not reported")
                : Value.Ok((int)power.BatteryPercent, PowerSrc),
            power.AcLine switch
            {
                0 => Value.Ok(false, PowerSrc),
                1 => Value.Ok(true, PowerSrc),
                _ => Value.Unsupported<bool>(PowerSrc, "power source not reported"),
            },
            Whole(Capacity(pack, pack?.DesignedCapacity, noteTotal)),
            Whole(Capacity(pack, pack?.FullChargedCapacity, noteTotal)),
            Whole(Wear(pack)),
            system.Count > 1 ? Value.Unsupported<int>(InfoSrc, $"this PC has {system.Count} batteries and each has its own count") : Whole(Cycles(pack)),
            new BatteryDetails(
                Whole(Chemistry(pack)),
                StateText(battery, power, noteMany),
                battery?.Voltage is { } v && v != BatteryNative.Unknown && v > 0 && v < 100_000
                    ? noteMany is null ? Value.Ok((int)v, StatusSrc) : Probe.Note((int)v, StatusSrc, noteMany)
                    : Value.Unsupported<int>(StatusSrc, battery is null ? NoInterface : "voltage not reported"),
                power.LifeSeconds == BatteryNative.Unknown
                    ? Value.Unsupported<int>(PowerSrc, "only known while running on battery")
                    : Value.Ok((int)((power.LifeSeconds + 30) / 60), PowerSrc),
                // True only when a battery-class device that says "system battery" was seen. The battery value above is also Ok for a UPS
                // (Windows reports a USB UPS as a battery and the power status then says "a battery is present"), so Ok alone is not a laptop.
                // False only when every device was read and what Windows calls a battery is something else (a UPS); otherwise it is not known.
                system.Count > 0 ? Value.Ok(true, InfoSrc)
                : scan.Complete && scan.Batteries.Count > 0 ? Value.Ok(false, InfoSrc)
                : Value.Unsupported<bool>(InfoSrc, NoInterface)));
        return Value.Ok(hardware, "composite:battery");
    }

    /// <summary>
    /// The system batteries as one: capacities added up, chemistry only when they agree, no cycle count for more than one. A capacity that
    /// any of them does not report, or a battery device that could not be read, leaves that total unknown rather than too small.
    /// </summary>
    private static RawBattery? Combine(List<RawBattery> system, bool complete)
    {
        if (system.Count == 0)
        {
            return null;
        }

        uint Total(Func<RawBattery, uint> read)
        {
            var sum = 0UL;
            foreach (var battery in system)
            {
                var one = read(battery);
                if (one is 0 or BatteryNative.Unknown)
                {
                    return BatteryNative.Unknown;
                }

                sum += one;
            }

            return complete && sum < BatteryNative.Unknown ? (uint)sum : BatteryNative.Unknown;
        }

        var first = system[0];
        return first with
        {
            Capabilities = system.Aggregate(0u, (all, b) => all | b.Capabilities),
            Chemistry = complete && system.All(b => b.Chemistry.Equals(first.Chemistry, StringComparison.OrdinalIgnoreCase)) ? first.Chemistry : "",
            DesignedCapacity = Total(b => b.DesignedCapacity),
            FullChargedCapacity = Total(b => b.FullChargedCapacity),
            CycleCount = complete && system.Count == 1 ? first.CycleCount : BatteryNative.Unknown,
        };
    }

    /// <summary>
    /// The sampler's power source values from one power status: AC line, and (when the PC has a battery) charge and a coarse state. The same
    /// rules as <see cref="Build"/>: no battery is Unsupported with the reason, an unknown byte is "not reported", never 0 or "AC off".
    /// <paramref name="power"/> null means the call itself failed (<paramref name="failure"/> says how).
    /// </summary>
    public static PowerInfo BuildPower(RawPowerStatus? power, string? failure)
    {
        if (power is null)
        {
            var why = failure ?? "GetSystemPowerStatus failed";
            return new PowerInfo(Value.Failed<bool>(PowerSrc, why), Value.Failed<int>(PowerSrc, why), Value.Failed<string>(PowerSrc, why));
        }

        var ac = power.AcLine switch
        {
            0 => Value.Ok(false, PowerSrc),
            1 => Value.Ok(true, PowerSrc),
            _ => Value.Unsupported<bool>(PowerSrc, "power source not reported"),
        };

        if ((power.BatteryFlag & FlagNoBattery) != 0)
        {
            var why = power.BatteryFlag == Unknown ? "battery status not reported" : "no battery in this PC";
            return new PowerInfo(ac, Value.Unsupported<int>(PowerSrc, why), Value.Unsupported<string>(PowerSrc, why));
        }

        var percent = power.BatteryPercent == Unknown || power.BatteryPercent > 100
            ? Value.Unsupported<int>(PowerSrc, "charge level not reported")
            : Value.Ok((int)power.BatteryPercent, PowerSrc);
        var state = CoarseState(power) is { } text
            ? Value.Ok(text, PowerSrc)
            : Value.Unsupported<string>(PowerSrc, "charging state not reported");
        return new PowerInfo(ac, percent, state);
    }

    /// <summary>"charging", "plugged in" or "on battery" from the coarse flags; null when Windows reports neither.</summary>
    private static string? CoarseState(RawPowerStatus power) =>
        (power.BatteryFlag & 8) != 0 ? "charging" : power.AcLine == 1 ? "plugged in" : power.AcLine == 0 ? "on battery" : null;

    private const string NoInterface = "the battery driver gives no details to apps";

    private static Value<long> Capacity(RawBattery? battery, uint? raw, string? note)
    {
        if (battery is null || raw is null)
        {
            return Value.Unsupported<long>(InfoSrc, NoInterface);
        }

        if ((battery.Capabilities & BatteryNative.CapRelative) != 0)
        {
            return Value.Unsupported<long>(InfoSrc, "this battery reports a relative scale, not milliwatt-hours");
        }

        if (raw is 0 or BatteryNative.Unknown)
        {
            return Value.Unsupported<long>(InfoSrc, "this battery does not report its capacity");
        }

        return Probe.Note((long)raw.Value, InfoSrc, note ?? "milliwatt-hours as the battery reports them");
    }

    /// <summary>How much of the original capacity is gone: (1 - full / design) as a percentage, never below zero.</summary>
    public static Value<double> Wear(RawBattery? battery)
    {
        if (battery is null)
        {
            return Value.Unsupported<double>(InfoSrc, NoInterface);
        }

        var design = Capacity(battery, battery.DesignedCapacity, null);
        var full = Capacity(battery, battery.FullChargedCapacity, null);
        if (design.Status != ValueStatus.Ok || full.Status != ValueStatus.Ok)
        {
            return Value.Unsupported<double>(InfoSrc, "needs both the design and the full-charge capacity");
        }

        var wear = (1.0 - ((double)full.Data / design.Data)) * 100.0;
        return wear <= 0
            ? Probe.Note(0.0, InfoSrc, "full-charge capacity is at or above the design capacity")
            : Probe.Note(Math.Round(wear, 1), InfoSrc, "capacity now compared with capacity when new");
    }

    private static Value<int> Cycles(RawBattery? battery)
    {
        if (battery is null)
        {
            return Value.Unsupported<int>(InfoSrc, NoInterface);
        }

        // 0 is what many batteries send when they simply do not count cycles, so it is "not reported", not "brand new".
        return battery.CycleCount is 0 or BatteryNative.Unknown || battery.CycleCount > 100_000
            ? Value.Unsupported<int>(InfoSrc, "this battery does not report a cycle count")
            : Value.Ok((int)battery.CycleCount, InfoSrc);
    }

    private static Value<string> Chemistry(RawBattery? battery)
    {
        if (battery is null)
        {
            return Value.Unsupported<string>(InfoSrc, NoInterface);
        }

        return ChemistryName(battery.Chemistry) is { } name
            ? Value.Ok(name, InfoSrc)
            : string.IsNullOrWhiteSpace(battery.Chemistry)
                ? Value.Unsupported<string>(InfoSrc, "this battery does not report its type")
                : Value.Ok(battery.Chemistry, InfoSrc);
    }

    /// <summary>The four-letter chemistry code in BATTERY_INFORMATION as plain words. Null for a code this table does not know.</summary>
    public static string? ChemistryName(string code) => code.Trim().ToUpperInvariant() switch
    {
        "LION" => "Lithium-ion",
        "LIP" => "Lithium polymer",
        "NIMH" => "Nickel metal hydride",
        "NICD" => "Nickel cadmium",
        "PBAC" => "Lead acid",
        "ZNAR" => "Zinc air",
        "RAM" => "Rechargeable alkaline-manganese",
        _ => null,
    };

    private static Value<string> StateText(RawBattery? battery, RawPowerStatus power, string? note)
    {
        if (battery?.PowerState is not { } state)
        {
            // Fall back to the coarse flags GetSystemPowerStatus gives (8 = charging).
            var coarse = (power.BatteryFlag & 8) != 0 && power.BatteryFlag != Unknown ? "charging" : power.AcLine == 1 ? "plugged in" : power.AcLine == 0 ? "on battery" : null;
            return coarse is null
                ? Value.Unsupported<string>(PowerSrc, "charging state not reported")
                : Value.Ok(coarse, PowerSrc);
        }

        var text = StateName(state);
        return note is null ? Value.Ok(text, StatusSrc) : Probe.Note(text, StatusSrc, note);
    }

    /// <summary>BATTERY_STATUS power-state flags as words.</summary>
    public static string StateName(uint state)
    {
        var text = (state & Charging) != 0
            ? "charging"
            : (state & Discharging) != 0
                ? "discharging"
                : (state & Online) != 0
                    ? "plugged in, not charging"
                    : "idle";
        return (state & Critical) != 0 ? text + " (critical)" : text;
    }
}

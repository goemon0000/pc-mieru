using System.Collections;
using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.Core.Collection;

internal static class CpuThermalZones
{
    private const string ClassName = "MSAcpi_ThermalZoneTemperature";
    private const string Temperature = "CurrentTemperature";
    internal const string Source = @"WMI:root\wmi:MSAcpi_ThermalZoneTemperature.CurrentTemperature";

    internal static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Read(CancellationToken cancellationToken)
    {
        object? locator = null;
        object? service = null;
        object? results = null;
        object? schema = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (type is null)
            {
                return Format(Wmi.ClassNotRegistered, false, [], DateTimeOffset.UtcNow);
            }

            locator = Activator.CreateInstance(type);
            dynamic loc = locator!;
            service = loc.ConnectServer(".", @"root\wmi");
            dynamic svc = service;
            // The synchronous query returns provider errors as HRESULTs. The semisynchronous
            // scripting enumerator can yield a null item instead, losing denial/unsupported.
            results = svc.ExecQuery($"SELECT InstanceName, {Temperature} FROM {ClassName}", "WQL", 0);
            var values = new SortedDictionary<string, uint?>(StringComparer.Ordinal);
            foreach (dynamic item in (IEnumerable)results!)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var instance = ReadProperty(item, "InstanceName") as string;
                    if (!string.IsNullOrWhiteSpace(instance))
                    {
                        var raw = ReadProperty(item, Temperature);
                        values[instance] = raw switch
                        {
                            uint value => value,
                            int value when value > 0 => (uint)value,
                            _ => null,
                        };
                    }
                }
                finally
                {
                    Release(item);
                }
            }

            var collectedUtc = DateTimeOffset.UtcNow;
            if (values.Count == 0)
            {
                return Format(0, false, [], collectedUtc);
            }

            // WBEM_FLAG_USE_AMENDED_QUALIFIERS requests the provider's descriptions as well as its units.
            schema = svc.Get(ClassName, 0x20000);
            var confirmed = HasConfirmedUnits(schema);
            return Format(0, confirmed, [.. values.Values], collectedUtc);
        }
        catch (COMException ex)
        {
            return Format(ex.HResult, false, [], DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            return (new CpuLiveValue("acpi:zones", DateTimeOffset.UtcNow, 0, Probe.FromException<double>(ex, Source)), []);
        }
        finally
        {
            Release(schema);
            Release(results);
            Release(service);
            Release(locator);
        }
    }

    private static object? ReadProperty(object item, string name)
    {
        object properties = ((dynamic)item).Properties_;
        object? property = null;
        try
        {
            property = ((dynamic)properties).Item(name);
            return ((dynamic)property).Value;
        }
        finally
        {
            Release(property);
            Release(properties);
        }
    }

    private static bool HasConfirmedUnits(object schema)
    {
        object? properties = null;
        object? property = null;
        object? qualifiers = null;
        try
        {
            properties = ((dynamic)schema).Properties_;
            property = ((dynamic)properties).Item(Temperature);
            if ((int)((dynamic)property).CIMType != 19) // CIM_UINT32
            {
                return false;
            }

            qualifiers = ((dynamic)property).Qualifiers_;
            string? units = null;
            string? description = null;
            foreach (dynamic qualifier in (IEnumerable)qualifiers)
            {
                try
                {
                    switch ((string)qualifier.Name)
                    {
                        case "Units": units = (object?)qualifier.Value as string; break;
                        case "Description": description = (object?)qualifier.Value as string; break;
                    }
                }
                finally
                {
                    Release(qualifier);
                }
            }

            return ConfirmsTenthsKelvin(units, description);
        }
        finally
        {
            Release(qualifiers);
            Release(property);
            Release(properties);
        }
    }

    internal static bool ConfirmsTenthsKelvin(string? units, string? description) =>
        units is null ? description?.Contains("tenths of degrees Kelvin", StringComparison.OrdinalIgnoreCase) == true
            : units.Trim().Equals("0.1 K", StringComparison.OrdinalIgnoreCase)
            || units.Trim().Equals("tenths of degrees Kelvin", StringComparison.OrdinalIgnoreCase);

    internal static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Format(
        int hresult, bool unitsConfirmed, IReadOnlyList<uint?> raw, DateTimeOffset utc)
    {
        CpuLiveValue State(Value<double> value) => new("acpi:zones", utc, 0, value);
        if (hresult != 0)
        {
            var status = unchecked((uint)hresult) switch
            {
                0x80041003 or 0x80070005 => ValueStatus.Denied,
                0x8004100C or 0x8004100E or 0x80041010 or 0x80041002 or 0x80040154 => ValueStatus.Unsupported,
                0x80043001 or 0x800705B4 => ValueStatus.Timeout,
                _ => ValueStatus.Error,
            };
            var reason = status == ValueStatus.Unsupported ? "zoneMissing" : $"WMI 0x{hresult:X8}";
            return (State(Value.Missing<double>(status, Source, reason)), []);
        }

        if (!raw.Any(value => value is > 0 and < uint.MaxValue))
        {
            return (State(Value.Unsupported<double>(Source, "zoneMissing")), []);
        }

        if (!unitsConfirmed)
        {
            return (State(Value.Unsupported<double>(Source, "zoneUnits")), []);
        }

        var zones = raw.Select((value, index) => new CpuLiveValue(FormattableString.Invariant($"acpi:zone:{index + 1}"), utc, 0,
            value is > 0 and < uint.MaxValue ? Value.Ok(value.Value / 10.0 - 273.15, Source) : Value.Unsupported<double>(Source, "zoneMissing"))).ToArray();
        return (State(Value.Ok((double)zones.Length, Source)), zones);
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }
}

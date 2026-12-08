using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.Core.Collection;

public static class CpuThermalZones
{
    private const string ClassName = "MSAcpi_ThermalZoneTemperature";
    private const string Temperature = "CurrentTemperature";
    public const string TargetPrefix = "acpi:zone:";
    public const string Source = @"WMI:root\wmi:MSAcpi_ThermalZoneTemperature.CurrentTemperature";

    public static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Read(CancellationToken cancellationToken)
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
            service = Invoke(locator!, "ConnectServer", BindingFlags.InvokeMethod, ".", @"root\wmi");
            // The synchronous query returns provider errors as HRESULTs. The semisynchronous
            // scripting enumerator can yield a null item instead, losing denial/unsupported.
            results = Invoke(service!, "ExecQuery", BindingFlags.InvokeMethod,
                $"SELECT InstanceName, {Temperature} FROM {ClassName}", "WQL", 0);
            var values = new SortedDictionary<string, uint?>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in (IEnumerable)results!)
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
            schema = Invoke(service!, "Get", BindingFlags.InvokeMethod, ClassName, 0x20000);
            var confirmed = HasConfirmedUnits(schema!);
            return Format(0, confirmed, [.. values], collectedUtc);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is COMException)
        {
            return Format(ex.InnerException.HResult, false, [], DateTimeOffset.UtcNow);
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

    // Invoke the scripting API through IDispatch without creating process-wide dynamic call sites.
    private static object? Invoke(object target, string member, BindingFlags kind, params object[] args) =>
        target.GetType().InvokeMember(member, kind | BindingFlags.OptionalParamBinding | BindingFlags.DoNotWrapExceptions,
            binder: null, target, args);

    private static object? ReadProperty(object item, string name)
    {
        var properties = Invoke(item, "Properties_", BindingFlags.GetProperty);
        object? property = null;
        try
        {
            property = Invoke(properties!, "Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, name);
            return Invoke(property!, "Value", BindingFlags.GetProperty);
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
            properties = Invoke(schema, "Properties_", BindingFlags.GetProperty);
            property = Invoke(properties!, "Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, Temperature);
            if (Invoke(property!, "CIMType", BindingFlags.GetProperty) is not 19) // CIM_UINT32
            {
                return false;
            }

            qualifiers = Invoke(property!, "Qualifiers_", BindingFlags.GetProperty);
            string? units = null;
            string? description = null;
            foreach (object qualifier in (IEnumerable)qualifiers!)
            {
                try
                {
                    switch (Invoke(qualifier, "Name", BindingFlags.GetProperty))
                    {
                        case "Units": units = Invoke(qualifier, "Value", BindingFlags.GetProperty) as string; break;
                        case "Description": description = Invoke(qualifier, "Value", BindingFlags.GetProperty) as string; break;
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
        int hresult, bool unitsConfirmed, IReadOnlyList<KeyValuePair<string, uint?>> raw, DateTimeOffset utc)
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
            var reason = status == ValueStatus.Unsupported ? "zoneClassMissing" : $"WMI 0x{hresult:X8}";
            return (State(Value.Missing<double>(status, Source, reason)), []);
        }

        var zones = raw.Select(item => new CpuLiveValue(TargetPrefix + item.Key, utc, 0,
            item.Value is not (> 0 and < uint.MaxValue) ? Value.Unsupported<double>(Source, "zoneMissing")
            : !unitsConfirmed ? Value.Unsupported<double>(Source, "zoneUnits")
            : Value.Ok(item.Value.Value / 10.0 - 273.15, Source))).ToArray();
        var valid = zones.Count(zone => zone.Measurement.IsOk);
        return (State(valid > 0 ? Value.Ok((double)valid, Source)
            : Value.Unsupported<double>(Source, raw.Any(item => item.Value is > 0 and < uint.MaxValue) ? "zoneUnits" : "zoneMissing")), zones);
    }

    // Only a completed enumeration can tell us that a previously seen name disappeared.
    public static IReadOnlyList<CpuLiveValue> WithGoneZones(
        IReadOnlyList<CpuLiveValue> previous, IReadOnlyList<CpuLiveValue> current, DateTimeOffset utc)
    {
        var names = current.Select(zone => zone.TargetId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. current, .. previous.Where(zone => !names.Contains(zone.TargetId))
            .Select(zone => new CpuLiveValue(zone.TargetId, utc, 0, Value.Gone<double>(Source)))];
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }
}

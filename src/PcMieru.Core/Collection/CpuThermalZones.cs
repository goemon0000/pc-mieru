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
        => Read(cancellationToken, (CpuLiveRead?)null);

    internal static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Read(
        CancellationToken cancellationToken, CpuLiveRead? read) =>
        ReadCore(cancellationToken, read, () => CreateLocator(cancellationToken, read), Release);

    private static object? CreateLocator(CancellationToken token, CpuLiveRead? read)
    {
        var type = CpuLiveRead.Call(read, token, () => Type.GetTypeFromProgID("WbemScripting.SWbemLocator"));
        return type is null ? null : CpuLiveRead.Call(read, token, () => Activator.CreateInstance(type));
    }

    internal static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Read(
        CancellationToken cancellationToken, Func<object?> createLocator, Action<object?> release, CpuLiveRead? read = null) =>
        ReadCore(cancellationToken, read, () => CpuLiveRead.Call(read, cancellationToken, createLocator), release);

    private static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) ReadCore(
        CancellationToken cancellationToken, CpuLiveRead? read, Func<object?> createLocator, Action<object?> release)
    {
        object? locator = null;
        object? service = null;
        object? results = null;
        object? schema = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            locator = createLocator();
            cancellationToken.ThrowIfCancellationRequested();
            if (locator is null)
            {
                return Format(Wmi.ClassNotRegistered, false, [], DateTimeOffset.UtcNow);
            }

            service = Invoke(cancellationToken, read, locator, "ConnectServer", BindingFlags.InvokeMethod, ".", @"root\wmi");
            // The synchronous query returns provider errors as HRESULTs. The semisynchronous
            // scripting enumerator can yield a null item instead, losing denial/unsupported.
            results = Invoke(cancellationToken, read, service!, "ExecQuery", BindingFlags.InvokeMethod,
                $"SELECT InstanceName, {Temperature} FROM {ClassName}", "WQL", 0);
            cancellationToken.ThrowIfCancellationRequested();
            var values = new SortedDictionary<string, uint?>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Enumerate(cancellationToken, read, (IEnumerable)results!, release))
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var instance = ReadProperty(cancellationToken, read, item, "InstanceName", release) as string;
                    if (!string.IsNullOrWhiteSpace(instance))
                    {
                        var raw = ReadProperty(cancellationToken, read, item, Temperature, release);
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
                    release(item);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            cancellationToken.ThrowIfCancellationRequested();
            var collectedUtc = DateTimeOffset.UtcNow;
            if (values.Count == 0)
            {
                return Format(0, false, [], collectedUtc);
            }

            // WBEM_FLAG_USE_AMENDED_QUALIFIERS requests the provider's descriptions as well as its units.
            schema = Invoke(cancellationToken, read, service!, "Get", BindingFlags.InvokeMethod, ClassName, 0x20000);
            var confirmed = HasConfirmedUnits(cancellationToken, read, schema!, release);
            cancellationToken.ThrowIfCancellationRequested();
            return Format(0, confirmed, [.. values], collectedUtc);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is COMException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Format(ex.InnerException.HResult, false, [], DateTimeOffset.UtcNow, read?.Expired == true);
        }
        catch (COMException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Format(ex.HResult, false, [], DateTimeOffset.UtcNow, read?.Expired == true);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (new CpuLiveValue("acpi:zones", DateTimeOffset.UtcNow, 0, Probe.FromException<double>(ex, Source)), []);
        }
        finally
        {
            release(schema);
            release(results);
            release(service);
            release(locator);
        }
    }

    // Invoke the scripting API through IDispatch without creating process-wide dynamic call sites.
    private static object? Invoke(CancellationToken cancellationToken, CpuLiveRead? read, object target, string member,
        BindingFlags kind, params object[] args)
    {
        using var operation = CpuLiveRead.Begin(read, cancellationToken);
        return target.GetType().InvokeMember(member, kind | BindingFlags.OptionalParamBinding | BindingFlags.DoNotWrapExceptions,
            binder: null, target, args);
    }

    private static IEnumerable<object> Enumerate(CancellationToken token, CpuLiveRead? read, IEnumerable items,
        Action<object?> release)
    {
        var enumerator = CpuLiveRead.Call(read, token, items.GetEnumerator);
        try
        {
            while (CpuLiveRead.Call(read, token, enumerator.MoveNext))
            {
                yield return CpuLiveRead.Call(read, token, () => enumerator.Current);
            }
        }
        finally
        {
            if (enumerator is IDisposable disposable)
            {
                disposable.Dispose();
            }
            else
            {
                release(enumerator);
            }
        }
    }

    private static object? ReadProperty(CancellationToken cancellationToken, CpuLiveRead? read, object item, string name,
        Action<object?> release)
    {
        var properties = Invoke(cancellationToken, read, item, "Properties_", BindingFlags.GetProperty);
        object? property = null;
        try
        {
            property = Invoke(cancellationToken, read, properties!, "Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, name);
            return Invoke(cancellationToken, read, property!, "Value", BindingFlags.GetProperty);
        }
        finally
        {
            release(property);
            release(properties);
        }
    }

    private static bool HasConfirmedUnits(CancellationToken cancellationToken, CpuLiveRead? read, object schema,
        Action<object?> release)
    {
        object? properties = null;
        object? property = null;
        object? qualifiers = null;
        try
        {
            properties = Invoke(cancellationToken, read, schema, "Properties_", BindingFlags.GetProperty);
            property = Invoke(cancellationToken, read, properties!, "Item", BindingFlags.InvokeMethod | BindingFlags.GetProperty, Temperature);
            if (Invoke(cancellationToken, read, property!, "CIMType", BindingFlags.GetProperty) is not 19) // CIM_UINT32
            {
                return false;
            }

            qualifiers = Invoke(cancellationToken, read, property!, "Qualifiers_", BindingFlags.GetProperty);
            string? units = null;
            string? description = null;
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var qualifier in Enumerate(cancellationToken, read, (IEnumerable)qualifiers!, release))
            {
                try
                {
                    switch (Invoke(cancellationToken, read, qualifier, "Name", BindingFlags.GetProperty))
                    {
                        case "Units": units = Invoke(cancellationToken, read, qualifier, "Value", BindingFlags.GetProperty) as string; break;
                        case "Description": description = Invoke(cancellationToken, read, qualifier, "Value", BindingFlags.GetProperty) as string; break;
                    }
                }
                finally
                {
                    release(qualifier);
                }
            }

            return ConfirmsTenthsKelvin(units, description);
        }
        finally
        {
            release(qualifiers);
            release(property);
            release(properties);
        }
    }

    internal static bool ConfirmsTenthsKelvin(string? units, string? description) =>
        units is null ? description?.Contains("tenths of degrees Kelvin", StringComparison.OrdinalIgnoreCase) == true
            : units.Trim().Equals("0.1 K", StringComparison.OrdinalIgnoreCase)
            || units.Trim().Equals("tenths of degrees Kelvin", StringComparison.OrdinalIgnoreCase);

    internal static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Format(
        int hresult, bool unitsConfirmed, IReadOnlyList<KeyValuePair<string, uint?>> raw, DateTimeOffset utc,
        bool deadlineExpired = false)
    {
        CpuLiveValue State(Value<double> value) => new("acpi:zones", utc, 0, value);
        if (hresult != 0)
        {
            var status = unchecked((uint)hresult) switch
            {
                0x80041003 or 0x80070005 => ValueStatus.Denied,
                0x8004100C or 0x8004100E or 0x80041010 or 0x80041002 or 0x80040154 => ValueStatus.Unsupported,
                // WBEM_E_CALL_CANCELLED may also come from the provider before our deadline.
                0x80041032 when deadlineExpired => ValueStatus.Timeout,
                0x00040004 or 0x80041069 or 0x80041088 or 0x800705B4 => ValueStatus.Timeout,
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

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

    /// <summary>
    /// The WMI connection of one sampling run. The locator and the service are made on the first read and kept for
    /// the next ones; each read still makes and releases its own query result, enumerator and class object. A read
    /// that does not finish normally drops the connection, so the next read connects again. Dispose never waits for
    /// a read: the read that is running drops the connection when it ends.
    /// </summary>
    internal sealed class Session(Func<object?>? createLocator = null, Action<object?>? release = null) : IDisposable
    {
        private readonly Action<object?> _release = release ?? Release;
        private readonly object _gate = new();
        private bool _reading;
        private bool _disposed;
        // Used only by the read that holds _reading, or by Dispose/the end of a read when none does.
        internal object? Locator;
        internal object? Service;

        public (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) Read(CancellationToken cancellationToken, CpuLiveRead? read)
        {
            bool own;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                own = !_reading;
                _reading = true;
            }

            Func<object?> make = createLocator is null
                ? () => CreateLocator(cancellationToken, read)
                : () => CpuLiveRead.Call(read, cancellationToken, createLocator);
            if (!own)
            {
                // Not expected (one read at a time), but never share a connection between two reads.
                return ReadCore(cancellationToken, read, make, _release);
            }

            try
            {
                return ReadCore(cancellationToken, read, make, _release, this);
            }
            finally
            {
                bool drop;
                lock (_gate)
                {
                    _reading = false;
                    drop = _disposed;
                }

                if (drop)
                {
                    Drop();
                }
            }
        }

        internal void Drop()
        {
            var (service, locator) = (Service, Locator);
            (Service, Locator) = (null, null);
            _release(service);
            _release(locator);
        }

        public void Dispose()
        {
            bool drop;
            lock (_gate)
            {
                _disposed = true;
                drop = !_reading;
            }

            if (drop)
            {
                Drop();
            }
        }
    }

    private static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) ReadCore(
        CancellationToken cancellationToken, CpuLiveRead? read, Func<object?> createLocator, Action<object?> release,
        Session? session = null)
    {
        object? locator = null;
        object? service = null;
        object? results = null;
        object? schema = null;
        var classOperation = true;
        var keep = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            locator = session?.Locator;
            if (locator is null)
            {
                locator = createLocator();
                if (session is not null)
                {
                    session.Locator = locator;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (locator is null)
            {
                return Format(Wmi.ClassNotRegistered, false, [], DateTimeOffset.UtcNow);
            }

            service = session?.Service;
            if (service is null)
            {
                service = Invoke(cancellationToken, read, locator, "ConnectServer", BindingFlags.InvokeMethod, ".", @"root\wmi");
                if (session is not null)
                {
                    session.Service = service;
                }
            }

            // The synchronous query returns provider errors as HRESULTs. The semisynchronous
            // scripting enumerator can yield a null item instead, losing denial/unsupported.
            results = Invoke(cancellationToken, read, service!, "ExecQuery", BindingFlags.InvokeMethod,
                $"SELECT InstanceName, {Temperature} FROM {ClassName}", "WQL", 0);
            cancellationToken.ThrowIfCancellationRequested();
            var values = new SortedDictionary<string, (uint? Raw, int HResult)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Enumerate(cancellationToken, read, (IEnumerable)results!, release))
            {
                classOperation = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var instance = ReadProperty(cancellationToken, read, item, "InstanceName", release) as string;
                    if (!string.IsNullOrWhiteSpace(instance))
                    {
                        values[instance] = ReadTemperature(cancellationToken, read, item, release);
                    }
                }
                finally
                {
                    release(item);
                }

                classOperation = true;
                cancellationToken.ThrowIfCancellationRequested();
            }

            cancellationToken.ThrowIfCancellationRequested();
            var collectedUtc = DateTimeOffset.UtcNow;
            var confirmed = false;
            if (values.Values.Any(value => IsUsable(value.Raw)))
            {
                // WBEM_FLAG_USE_AMENDED_QUALIFIERS requests the provider's descriptions as well as its units.
                schema = Invoke(cancellationToken, read, service!, "Get", BindingFlags.InvokeMethod, ClassName, 0x20000);
                classOperation = false;
                confirmed = HasConfirmedUnits(cancellationToken, read, schema!, release);
            }

            cancellationToken.ThrowIfCancellationRequested();
            keep = true;
            return FormatZones(confirmed, values.Select(item => (item.Key, item.Value.Raw, item.Value.HResult)), collectedUtc);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is COMException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Format(ex.InnerException.HResult, false, [], DateTimeOffset.UtcNow, read?.Expired == true, classOperation);
        }
        catch (COMException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Format(ex.HResult, false, [], DateTimeOffset.UtcNow, read?.Expired == true, classOperation);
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
            if (session is null)
            {
                release(service);
                release(locator);
            }
            else if (!keep)
            {
                session.Drop();
            }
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

            // For a scripting COM collection the framework's enumerator is a managed view over the IEnumVARIANT.
            // Leaving here early (cancel, timeout) would hand that reference to the finalizer. The RCW is private to
            // this loop and may have been counted more than once on the way in, so release it completely.
            if (enumerator is ICustomAdapter adapter && adapter.GetUnderlyingObject() is { } underlying)
            {
                release(new FinalRelease(underlying));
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

    private static (uint? Raw, int HResult) ReadTemperature(CancellationToken token, CpuLiveRead? read, object item,
        Action<object?> release)
    {
        try
        {
            var raw = ReadProperty(token, read, item, Temperature, release);
            return (raw switch
            {
                uint value => value,
                int value when value > 0 => (uint)value,
                _ => null,
            }, 0);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException or TimeoutException))
        {
            token.ThrowIfCancellationRequested();
            return (null, ex is TargetInvocationException { InnerException: COMException inner } ? inner.HResult : ex.HResult);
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
        bool deadlineExpired = false, bool classOperation = true)
    {
        CpuLiveValue State(Value<double> value) => new("acpi:zones", utc, 0, value);
        if (hresult != 0)
        {
            var status = unchecked((uint)hresult) switch
            {
                0x80041003 or 0x80070005 => ValueStatus.Denied,
                0x8004100C or 0x8004100E or 0x80041010 or 0x80041002 or 0x80040154 when classOperation => ValueStatus.Unsupported,
                // WBEM_E_CALL_CANCELLED may also come from the provider before our deadline.
                0x80041032 when deadlineExpired => ValueStatus.Timeout,
                0x00040004 or 0x80041069 or 0x80041088 or 0x800705B4 => ValueStatus.Timeout,
                _ => ValueStatus.Error,
            };
            var reason = status == ValueStatus.Unsupported ? "zoneClassMissing" : $"WMI 0x{hresult:X8}";
            return (State(Value.Missing<double>(status, Source, reason)), []);
        }

        return FormatZones(unitsConfirmed, raw.Select(item => (item.Key, item.Value, 0)), utc);
    }

    private static bool IsUsable(uint? value) => value is > 0 and < uint.MaxValue;

    private static (CpuLiveValue State, IReadOnlyList<CpuLiveValue> Zones) FormatZones(
        bool unitsConfirmed, IEnumerable<(string Name, uint? Raw, int HResult)> readings, DateTimeOffset utc)
    {
        var zones = readings.Select(item => new CpuLiveValue(TargetPrefix + item.Name, utc, 0,
            FormatTemperature(item.Raw, item.HResult, unitsConfirmed))).ToArray();
        var valid = zones.Count(zone => zone.Measurement.IsOk);
        var state = valid > 0 ? Value.Ok((double)valid, Source)
            : Value.Unsupported<double>(Source, zones.Any(zone => zone.Measurement.Detail == "zoneUnits") ? "zoneUnits" : "zoneMissing");
        return (new CpuLiveValue("acpi:zones", utc, 0, state), zones);
    }

    private static Value<double> FormatTemperature(uint? raw, int hresult, bool unitsConfirmed)
    {
        return unchecked((uint)hresult) switch
        {
            0 or 0x80041002 when !IsUsable(raw) => Value.Unsupported<double>(Source, "zoneMissing"),
            0 when !unitsConfirmed => Value.Unsupported<double>(Source, "zoneUnits"),
            0 => Value.Ok(raw.GetValueOrDefault() / 10.0 - 273.15, Source),
            0x80041003 or 0x80070005 => Value.Missing<double>(ValueStatus.Denied, Source, $"WMI 0x{hresult:X8}"),
            _ => Value.Missing<double>(ValueStatus.Error, Source, $"WMI 0x{hresult:X8}"),
        };
    }

    // Only a completed enumeration can tell us that a previously seen name disappeared.
    public static IReadOnlyList<CpuLiveValue> WithGoneZones(
        IReadOnlyList<CpuLiveValue> previous, IReadOnlyList<CpuLiveValue> current, DateTimeOffset utc)
    {
        var names = current.Select(zone => zone.TargetId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. current, .. previous.Where(zone => !names.Contains(zone.TargetId))
            .Select(zone => new CpuLiveValue(zone.TargetId, utc, 0, Value.Gone<double>(Source)))];
    }

    /// <summary>Asks the release callback to drop every reference to a COM object that nothing else uses.</summary>
    internal readonly record struct FinalRelease(object Target);

    private static void Release(object? value)
    {
        if (value is FinalRelease final)
        {
            if (Marshal.IsComObject(final.Target))
            {
                Marshal.FinalReleaseComObject(final.Target);
            }

            return;
        }

        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }
}

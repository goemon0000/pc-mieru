using System.Security.Cryptography;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.SensorHost;

internal static class DisplayProtectionProbe
{
    public static (DisplayProtectionReport Report, string? Token) Read(
        Guid session, long deadline, Action<string, DisplayProtectionReport?, string?> progress)
    {
        if (DisplayProtectionDesktop.Denial() is { } denial)
        {
            return (Failure(ValueStatus.Denied, denial), null);
        }

        var paths = Topology(out var error);
        if (paths is null)
        {
            return (Failure(DisplayProtection.CcdError(error), $"{DisplayProtection.Ccd}: Win32 {error}"), null);
        }

        var taken = DateTime.UtcNow;
        var token = TopologyToken(paths, session);
        var rows = new DisplayProtectionRow[Math.Min(paths.Length, DisplayProtection.MaxPaths)];
        for (var i = 0; i < rows.Length; i++)
        {
            var technology = paths[i].Display.OutputTechnology;
            var output = DisplayProtection.Technology(technology);
            rows[i] = DisplayProtection.Missing(new DisplayProtectionRow(
                FormattableString.Invariant($"{token}-{i + 1}"), FormattableString.Invariant($"Screen {i + 1}"),
                taken, output == "UNKNOWN" ? Value.Unsupported<string>(DisplayProtection.Ccd, $"Unknown output technology {technology}")
                    : Value.Ok(output, DisplayProtection.Ccd),
                default, default, default, "indeterminate", []),
                ValueStatus.NotCollected, "apiUnavailable", "OPM status not yet collected");
        }

        var baseline = new DisplayProtectionReport(taken, 0, ValueStatus.Ok, rows,
            Value.NotCollected<bool>(DisplayProtection.PlayReady), paths.Length - rows.Length);
        progress(DisplayProtectionProtocol.Baseline, baseline, token);
        var observed = (DisplayProtectionRow[])rows.Clone();
        var mapped = (ProtectionPath[])paths.Clone();
        for (var i = 0; i < observed.Length; i++)
        {
            var start = Environment.TickCount64;
            if (start >= deadline)
            {
                return (Failure(ValueStatus.Timeout, "deadlineExceeded"), null);
            }

            progress(DisplayProtectionProtocol.BeginRoute, null, null);
            mapped[i] = DisplayConfig.ResolveProtectionNames(paths[i]);
            observed[i] = ReadRoute(mapped[i], mapped, observed[i], Math.Min(deadline, start + DisplayProtection.RouteMs));
            progress(DisplayProtectionProtocol.EndRoute, null, null);
        }

        var playReady = Environment.TickCount64 < deadline
            ? PlayReadyProbe.Read()
            : Value.Missing<bool>(ValueStatus.Timeout, DisplayProtection.PlayReady, "deadlineExceeded");
        var adapters = observed.Length > 0 && Environment.TickCount64 < deadline ? Dxgi.Enumerate(out _) ?? [] : [];
        var current = Topology(out var currentError);
        if (DisplayProtectionDesktop.Denial() is { } laterDenial)
        {
            return (Failure(ValueStatus.Denied, laterDenial), null);
        }

        if (current is null)
        {
            return (Failure(DisplayProtection.CcdError(currentError),
                $"{DisplayProtection.Ccd}: post-query Win32 {currentError}; earlier observations discarded"), null);
        }

        if (!paths.SequenceEqual(current) || observed.Any(row => row.ReasonCodes.Contains("topologyChanged")))
        {
            return (DisplayProtection.Changed(baseline), null);
        }

        token = TopologyToken(mapped, session);
        for (var i = 0; i < observed.Length; i++)
        {
            var row = observed[i];
            if ((row.ConnectorType.IsOk || row.HdcpCapability.IsOk || row.HdcpActual.IsOk) &&
                !DisplayProtection.CanMap(mapped[i], mapped))
            {
                row = DisplayProtection.Missing(row, ValueStatus.Unsupported, "ambiguousOutput",
                    "DisplayConfigGetDeviceInfo: more than one path names the same monitor or GDI source");
            }

            observed[i] = row with
            {
                DisplayId = FormattableString.Invariant($"{token}-{i + 1}"),
                AdapterVendor = DisplayProtection.AdapterVendor(mapped[i].Display, adapters),
            };
        }

        return (baseline with { Displays = observed, PlayReadyHardwareDrm = playReady }, token);
    }

    public static DisplayProtectionReport Failure(ValueStatus status, string detail) =>
        DisplayProtection.Empty(status, detail);

    private static ProtectionPath[]? Topology(out int error) => DisplayConfig.QueryProtectionPaths(out error)
        ?.OrderBy(path => path.Display.AdapterLuidHigh).ThenBy(path => path.Display.AdapterLuidLow)
        .ThenBy(path => path.Display.TargetId).ThenBy(path => path.SourceLuidHigh).ThenBy(path => path.SourceLuidLow)
        .ThenBy(path => path.Display.SourceId).ToArray();

    private static DisplayProtectionRow ReadRoute(ProtectionPath path, ProtectionPath[] topology,
        DisplayProtectionRow row, long deadline)
    {
        if (Environment.TickCount64 >= deadline)
        {
            return TimedOut(row);
        }

        if (path.GdiNameError != 0 || path.TargetNameError != 0)
        {
            var (api, code) = path.GdiNameError != 0 ? ("GET_SOURCE_NAME", path.GdiNameError) : ("GET_TARGET_NAME", path.TargetNameError);
            var status = DisplayProtection.CcdError(code);
            return DisplayProtection.Missing(row, status, status == ValueStatus.Denied ? "accessDenied" : DisplayProtection.UnmappableReason(path),
                $"DisplayConfigGetDeviceInfo({api}): Win32 {code}");
        }

        if (!DisplayProtection.CanMap(path, topology))
        {
            return DisplayProtection.Missing(row, ValueStatus.Unsupported, DisplayProtection.UnmappableReason(path),
                "DisplayConfig: no unique local source, target and device path (clone, indirect or unavailable output)");
        }

        var (monitor, detail, mappingStatus) = DisplayProtectionDesktop.Map(path);
        if (monitor == 0)
        {
            return DisplayProtection.Missing(row, mappingStatus, mappingStatus == ValueStatus.Denied ? "accessDenied" : "ambiguousOutput", detail);
        }

        if (Environment.TickCount64 >= deadline)
        {
            return TimedOut(row);
        }

        var answer = OpmOutput.Read(monitor, row, deadline) with { TakenAtUtc = DateTime.UtcNow };
        if (Environment.TickCount64 >= deadline)
        {
            return TimedOut(row);
        }

        var current = DisplayConfig.ResolveProtectionNames(path);
        if (current != path || DisplayProtectionDesktop.Map(current).Monitor != monitor)
        {
            return DisplayProtection.Missing(row, ValueStatus.Gone, "topologyChanged",
                "DisplayConfigGetDeviceInfo/EnumDisplayMonitors/GetMonitorInfoW: monitor mapping changed during OPM read");
        }

        return answer;
    }

    private static DisplayProtectionRow TimedOut(DisplayProtectionRow row) =>
        DisplayProtection.Missing(row, ValueStatus.Timeout, "deadlineExceeded", "OPM route deadline");

    private static string TopologyToken(ProtectionPath[] paths, Guid session)
    {
        // Raw identifiers are only compared here. The report and its pipe messages contain a
        // session-specific opaque token and ordinal, with no monitor names or paths.
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            foreach (var path in paths)
            {
                var target = path.Display;
                writer.Write(path.SourceLuidLow);
                writer.Write(path.SourceLuidHigh);
                writer.Write(target.SourceId);
                writer.Write(target.AdapterLuidLow);
                writer.Write(target.AdapterLuidHigh);
                writer.Write(target.TargetId);
                writer.Write(path.GdiName ?? "");
                writer.Write(path.GdiNameError);
                writer.Write(path.TargetNameError);
                writer.Write(target.DevicePath ?? "");
                writer.Write(path.TargetAvailable);
                writer.Write(target.OutputTechnology);
                writer.Write(target.Width ?? -1);
                writer.Write(target.Height ?? -1);
                writer.Write(target.RefreshHz ?? -1);
                writer.Write(path.Rotation);
                writer.Write(path.Scaling);
                writer.Write(path.PathFlags);
                writer.Write(path.SourceX ?? 0);
                writer.Write(path.SourceY ?? 0);
                writer.Write(path.SourceStatus);
                writer.Write(path.TargetStatus);
            }
        }

        return Convert.ToHexString(HMACSHA256.HashData(session.ToByteArray(), buffer.GetBuffer().AsSpan(0, (int)buffer.Length)).AsSpan(0, 16));
    }
}

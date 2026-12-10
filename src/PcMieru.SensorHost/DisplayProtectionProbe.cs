using System.Security.Cryptography;
using PcMieru.Core;
using PcMieru.Core.Hardware.Display;
using PcMieru.Core.Hardware.Native;

namespace PcMieru.SensorHost;

internal static class DisplayProtectionProbe
{
    private static Value<bool> PlayReadyAvailability() => Value.Unsupported<bool>(DisplayProtection.PlayReady,
        "Read-only availability for the unpackaged desktop build has not been verified");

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

        var baseline = new DisplayProtectionReport(taken, 0, ValueStatus.Ok, rows, PlayReadyAvailability(), paths.Length - rows.Length);
        progress(DisplayProtectionProtocol.Baseline, baseline, token);
        var observed = (DisplayProtectionRow[])rows.Clone();
        for (var i = 0; i < observed.Length; i++)
        {
            if (Environment.TickCount64 >= deadline)
            {
                observed[i] = DisplayProtection.Missing(observed[i], ValueStatus.Timeout, "deadlineExceeded", "Overall diagnosis deadline");
                continue;
            }

            progress(DisplayProtectionProtocol.BeginRoute, null, null);
            observed[i] = ReadRoute(paths[i], paths, observed[i]);
            progress(DisplayProtectionProtocol.EndRoute, null, null);
        }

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

        if (!paths.SequenceEqual(current))
        {
            return (DisplayProtection.Changed(baseline), null);
        }

        return (baseline with { Displays = observed }, token);
    }

    public static DisplayProtectionReport Failure(ValueStatus status, string detail) =>
        DisplayProtection.Empty(status, detail) with { PlayReadyHardwareDrm = PlayReadyAvailability() };

    private static ProtectionPath[]? Topology(out int error) => DisplayConfig.QueryProtectionPaths(out error)
        ?.OrderBy(path => path.Display.AdapterLuidHigh).ThenBy(path => path.Display.AdapterLuidLow)
        .ThenBy(path => path.Display.TargetId).ThenBy(path => path.SourceLuidHigh).ThenBy(path => path.SourceLuidLow)
        .ThenBy(path => path.Display.SourceId).ToArray();

    private static DisplayProtectionRow ReadRoute(ProtectionPath path, ProtectionPath[] topology, DisplayProtectionRow row)
    {
        if (path.GdiNameError != 0)
        {
            var status = DisplayProtection.CcdError(path.GdiNameError);
            return DisplayProtection.Missing(row, status, status == ValueStatus.Denied ? "accessDenied" : "ambiguousOutput",
                $"DisplayConfigGetDeviceInfo(GET_SOURCE_NAME): Win32 {path.GdiNameError}");
        }

        if (!DisplayProtection.CanMap(path, topology))
        {
            return DisplayProtection.Missing(row, ValueStatus.Unsupported, "ambiguousOutput",
                "DisplayConfig: no unique local source, target and device path (clone, indirect or unavailable output)");
        }

        var (monitor, detail) = DisplayProtectionDesktop.Map(path);
        if (monitor == 0)
        {
            return DisplayProtection.Missing(row, ValueStatus.Unsupported, "ambiguousOutput", detail);
        }

        var answer = OpmOutput.Read(monitor, row);
        if (DisplayProtectionDesktop.Map(path).Monitor != monitor)
        {
            return DisplayProtection.Missing(row, ValueStatus.Gone, "topologyChanged",
                "EnumDisplayMonitors/GetMonitorInfoW: monitor mapping changed during OPM read");
        }

        return answer with { TakenAtUtc = DateTime.UtcNow };
    }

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
                writer.Write(target.DevicePath ?? "");
                writer.Write(path.TargetAvailable);
                writer.Write(target.OutputTechnology);
                writer.Write(target.Width ?? -1);
                writer.Write(target.Height ?? -1);
                writer.Write(target.RefreshHz ?? -1);
                writer.Write(path.Rotation);
                writer.Write(path.SourceStatus);
                writer.Write(path.TargetStatus);
            }
        }

        return Convert.ToHexString(HMACSHA256.HashData(session.ToByteArray(), buffer.GetBuffer().AsSpan(0, (int)buffer.Length)).AsSpan(0, 16));
    }
}

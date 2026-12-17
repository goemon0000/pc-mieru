using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// The GPU detail request of PCMieru.SensorHost, kept in Core so it can be tested without starting the child (SensorHost uses it through the
/// internals grant). The parent writes one line to the child's stdin per change, next to the cadence lines: <c>detail &lt;gpu id&gt;</c> to
/// start reading the detail of that one GPU, <c>detail off</c> to stop. Anything else (including a bad id) is ignored and changes nothing,
/// and the cadence control (<see cref="SensorCadence"/>) ignores these lines in turn. With no request the child takes no detail at all.
/// The stdin reader thread only records the request; the sampling loop reads <see cref="Current"/> at its next boundary.
/// </summary>
internal sealed class GpuDetailTarget
{
    private const string Lead = "detail ";
    private const string Stop = "off";

    /// <summary>The longest GPU id accepted ("luid_0x00000000_0x0000abcd" is 26 characters).</summary>
    public const int MaxIdChars = 64;

    private string? _id;

    /// <summary>The GPU the app wants the detail of right now, or null for none.</summary>
    public string? Current => Volatile.Read(ref _id);

    /// <summary>The wire form of a request: <c>detail off</c> for null, otherwise <c>detail &lt;id&gt;</c>. Throws for an id that would be refused.</summary>
    public static string Line(string? gpuId)
    {
        if (gpuId is null)
        {
            return Lead + Stop;
        }

        return IsValidId(gpuId) ? Lead + gpuId : throw new ArgumentException("not a GPU id", nameof(gpuId));
    }

    /// <summary>True for the ids SensorHost makes: the adapter LUID text or "nvml:N" / "adlx:N". Letters, digits and ":", "_", ".", "-" only.</summary>
    public static bool IsValidId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdChars)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is ':' or '_' or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A line from stdin as a request. True only for <c>detail off</c> and <c>detail &lt;valid id&gt;</c>; everything else is ignored. Safe to
    /// call from the stdin reader thread while the sampling loop runs.
    /// </summary>
    public bool TryRequest(string? line)
    {
        if (line is null)
        {
            return false;
        }

        var text = line.Trim();
        if (!text.StartsWith(Lead, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = text[Lead.Length..].Trim();
        if (rest == Stop)
        {
            Volatile.Write(ref _id, null);
            return true;
        }

        if (!IsValidId(rest))
        {
            return false;
        }

        Volatile.Write(ref _id, rest);
        return true;
    }
}

/// <summary>
/// A detail answer of the SensorHost client: the reading (or why there is none) with the frame it came from. The reading says when it was
/// taken, so a value that arrived late is still shown with its own time.
/// </summary>
internal readonly record struct GpuDetailView(GpuDetailReading? Reading, ValueStatus Status, string Reason, SourceOrigin? Origin)
{
    /// <summary>
    /// True for the answer of a GPU whose detail the breaker switched off. That is a standing state the app chose (the detail is not asked again
    /// until restart), not a read that failed, so its status is Unsupported and never Error. Callers tell it from "this GPU has no vendor reader"
    /// by this.
    /// </summary>
    public bool IsDetailDisabled => Status == ValueStatus.Unsupported && Reason == SensorHostClient.DetailDisabledReason;
}

/// <summary>Checks of a detail before it is believed: its version, its id, its time and the length of every text. Never throws.</summary>
internal static class GpuDetailCheck
{
    /// <summary>Null when the detail may be used for <paramref name="expectedGpuId"/>; otherwise the reason it is not.</summary>
    public static string? Reject(GpuDetailReading? detail, string expectedGpuId)
    {
        if (detail is null)
        {
            return "the frame had no GPU detail";
        }

        if (!string.Equals(detail.SchemaVersion, GpuDetailReading.CurrentSchemaVersion, StringComparison.Ordinal))
        {
            return $"SensorHost speaks GPU detail version {Clip(detail.SchemaVersion)}, this app expects {GpuDetailReading.CurrentSchemaVersion}";
        }

        if (!GpuDetailTarget.IsValidId(detail.GpuId) || !string.Equals(detail.GpuId, expectedGpuId, StringComparison.Ordinal))
        {
            return "the GPU detail is about another GPU";
        }

        if (detail.CapturedMonotonicUs <= 0 || detail.IntervalMs < 0 || detail.IntervalMs > 60_000)
        {
            return "the GPU detail came without a capture time or period";
        }

        if (detail.Provider is not ("nvml" or "adlx" or "igcl"))
        {
            return "the GPU detail did not say which library it came from";
        }

        if (detail.PcieMaxScope is not (GpuDetailReading.ScopeLink or GpuDetailReading.ScopeDevice or GpuDetailReading.ScopeUnknown))
        {
            return "the GPU detail had an unknown PCIe maximum scope";
        }

        foreach (var text in new[] { detail.Vbios, detail.VramType })
        {
            if (text.Data is { Length: > GpuDetailReading.MaxTextChars })
            {
                return "a text in the GPU detail was far longer than any reading";
            }
        }

        return null;
    }

    private static string Clip(string? text) => text is null ? "?" : text.Length > 12 ? text[..12] : text;
}

using System.Text.Json.Serialization;
using PcMieru.Wire;
using System.Text.Json.Nodes;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Reporting;

namespace PcMieru.Core;

/// <summary>On-demand parts detail for one read-only client session.</summary>
public interface IReadOnlyHardwareDetails
{
    Task<HardwareDetailPage> ReadAsync(HardwareDetailQuery query, CancellationToken ct = default);
}

[JsonConverter(typeof(CamelCaseEnumConverter<HardwareDetailView>))]
public enum HardwareDetailView { Static, Live }

public sealed record HardwareDetailQuery(
    HardwareCategory Category, HardwareDetailView View, string? DeviceId, int Offset, int Limit);

public sealed record HardwareDetailPage(
    DateTimeOffset TakenAtUtc, long TopologyGeneration, ValueStatus ItemsState,
    IReadOnlyList<HardwareDetailItem> Items, int? NextOffset = null, SerialMatcher? Serials = null);

public sealed record HardwareDetailItem(string DeviceId, string Kind, JsonObject Fields);

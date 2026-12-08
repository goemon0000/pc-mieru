namespace PcMieru.Core.Hardware.Model;

/// <summary>An on-demand parts view. Kept outside HardwareInfo and its existing wire contracts.</summary>
public sealed record StaticPartDetails(IReadOnlyList<StaticPartField> Fields, IReadOnlyList<StaticPartSection> Sections);

public sealed record StaticPartSection(string Id, string Title, IReadOnlyList<StaticPartField> Fields, bool LocalizeTitle = true);

public sealed record StaticPartData(string? Text = null, int? Int32 = null, long? Int64 = null, bool? Boolean = null);

public sealed record StaticPartField(string Key, Value<StaticPartData> Value)
{
    internal static StaticPartField From(string key, Value<string> value) =>
        new(key, new Value<StaticPartData>(value.IsOk ? new(Text: value.Data) : null, value.Status, value.Source, value.Detail));

    internal static StaticPartField From(string key, Value<int> value) =>
        new(key, new Value<StaticPartData>(value.IsOk ? new(Int32: value.Data) : null, value.Status, value.Source, value.Detail));

    internal static StaticPartField From(string key, Value<long> value) =>
        new(key, new Value<StaticPartData>(value.IsOk ? new(Int64: value.Data) : null, value.Status, value.Source, value.Detail));

    internal static StaticPartField From(string key, Value<bool> value) =>
        new(key, new Value<StaticPartData>(value.IsOk ? new(Boolean: value.Data) : null, value.Status, value.Source, value.Detail));
}

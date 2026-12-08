namespace PcMieru.Core.Hardware.Model;

/// <summary>An on-demand parts view. Kept outside HardwareInfo and its existing wire contracts.</summary>
public sealed record StaticPartDetails(IReadOnlyList<StaticPartField> Fields, IReadOnlyList<StaticPartSection> Sections);

public sealed record StaticPartSection(string Id, string Title, IReadOnlyList<StaticPartField> Fields, bool LocalizeTitle = true);

public sealed record StaticPartField(string Key, Value<object> Value)
{
    internal static StaticPartField From<T>(string key, Value<T> value) =>
        new(key, new Value<object>(value.IsOk ? value.Data : null, value.Status, value.Source, value.Detail));
}

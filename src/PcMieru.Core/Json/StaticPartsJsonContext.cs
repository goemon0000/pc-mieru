using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Core;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StaticPartDetails))]
[JsonSerializable(typeof(StaticPartData))]
internal partial class StaticPartsJsonContext : JsonSerializerContext
{
    // Consult the generated context only if the preceding resolvers have no metadata for the type.
    internal sealed class Resolver : IJsonTypeInfoResolver
    {
        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options) =>
            ((IJsonTypeInfoResolver)Default).GetTypeInfo(type, options);
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcMieru.Core.Hardware.Display;

internal sealed record DisplayProtectionMessage(
    long Request, long Tick, string Kind, DisplayProtectionReport? Report = null, string? TopologyToken = null);

internal static class DisplayProtectionProtocol
{
    public const string Prefix = "display-protection/1 ";
    public const string OnlyArgument = "--display-protection-only";
    public const string Baseline = "baseline";
    public const string BeginRoute = "beginRoute";
    public const string EndRoute = "endRoute";
    public const string Done = "done";

    public static string Command(long request, long deadline, Guid session) =>
        FormattableString.Invariant($"{Prefix}{request} {deadline} {session:N}");

    public static bool TryCommand(string line, out long request, out long deadline, out Guid session)
    {
        request = deadline = 0;
        session = default;
        if (!line.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var arguments = line.AsSpan(Prefix.Length);
        var separator = arguments.IndexOf(' ');
        if (separator <= 0 || !long.TryParse(arguments[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out request) || request <= 0)
        {
            return false;
        }

        arguments = arguments[(separator + 1)..];
        separator = arguments.IndexOf(' ');
        return separator > 0 &&
            long.TryParse(arguments[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out deadline) &&
            Guid.TryParseExact(arguments[(separator + 1)..], "N", out session) && session != Guid.Empty;
    }

    public static DisplayProtectionMessage? Parse(string line)
    {
        if (line.Length > 48 * 1024 || !line.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var message = JsonSerializer.Deserialize(line[Prefix.Length..], DisplayProtectionPipeJson.Default.DisplayProtectionMessage);
            if (message?.Report is { } report &&
                (report.Displays is null || report.Displays.Any(row => row?.ReasonCodes is null)))
            {
                return null;
            }

            return message;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or
            ArgumentException or NotSupportedException)
        {
            // Malformed diagnostic frames must not interrupt the multiplexed sensor stream.
            return null;
        }
    }

    public static string Line(DisplayProtectionMessage message) =>
        Prefix + JsonSerializer.Serialize(message, DisplayProtectionPipeJson.Default.DisplayProtectionMessage);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DisplayProtectionMessage))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
internal partial class DisplayProtectionPipeJson : JsonSerializerContext;

internal sealed class DisplayProtectionDeadline(long overall)
{
    private long? _route;
    public long Expires => Math.Min(overall, _route ?? overall);
    public bool Accepts(long tick) => tick <= Expires;
    public void BeginRoute(long tick) => _route = tick + DisplayProtection.RouteMs;
    public void EndRoute() => _route = null;
}

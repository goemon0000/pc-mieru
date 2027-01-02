using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PcMieru.Wire;

namespace PcMieru.Core.Resale;

/// <summary>What the buyer typed from a listing page (docs/SPEC-RESALE.md §7.1). It is no measurement, so it never enters a pcm-condition/1 document.</summary>
public sealed partial record ListingClaims(string Cpu = "", string Memory = "", string Storage = "")
{
    private const long Gib = 1073741824;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Cpu) && string.IsNullOrWhiteSpace(Memory) && string.IsNullOrWhiteSpace(Storage);

    /// <summary>Only the installed memory is judged. A CPU name and the drives are written in too many ways to call them equal or different.</summary>
    public ClaimCheck CheckMemory(ConditionMemory measured)
    {
        if (string.IsNullOrWhiteSpace(Memory)) return ClaimCheck.NotStated;
        if (Installed(measured) is not { } installed) return measured.TotalBytes.IsOk ? ClaimCheck.ByEye : ClaimCheck.NotMeasured;
        if (Bytes(Memory) is not { } claimed) return ClaimCheck.ByEye;
        if (claimed == installed) return ClaimCheck.Same;
        // Windows refuses a total that is less than what it can use, so its total shows that no module is missing from the list. The USB edition adds
        // up the same list: memory that the firmware does not list would look like a difference there.
        return measured.TotalBytes.Source == "winapi" ? ClaimCheck.Different : ClaimCheck.ByEye;
    }

    /// <summary>The sum of the modules, when the total agrees and it is a whole number of GB. Anything else means that one of the two is not the installed size.</summary>
    public static long? Installed(ConditionMemory memory)
    {
        if (!memory.TotalBytes.IsOk || !memory.Modules.IsOk || memory.Modules.Data is not { Length: > 0 } modules || modules.Any(m => !m.CapacityBytes.IsOk)) return null;
        var sum = modules.Sum(m => m.CapacityBytes.Data);
        return sum > 0 && sum == memory.TotalBytes.Data && sum % Gib == 0 ? sum : null;
    }

    private static long? Bytes(string text)
    {
        // Full-width digits and letters are common in Japanese listings. Only those are folded: NFKC would also turn "16¹" into "161".
        var folded = string.Concat(text.Select(c => c is >= '\uFF01' and <= '\uFF5E' ? (char)(c - 0xFEE0) : c == '\u3000' ? ' ' : c));
        // "8GB x 2", "15.7GB" and other forms are left to the reader.
        var match = Size().Match(folded);
        return match.Success && int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) is > 0 and var size ? size * Gib : null;
    }

    [GeneratedRegex(@"^\s*([0-9]{1,5})\s*(?:GB)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Size();
}

[JsonConverter(typeof(CamelCaseEnumConverter<ClaimCheck>))]
public enum ClaimCheck { NotStated, NotMeasured, ByEye, Same, Different }

public sealed partial class ConditionRenderer
{
    /// <summary>The typed listing next to the measurement. There is no overall verdict.</summary>
    public static string RenderClaims(ListingClaims claims, ConditionDocument document, Language language, TimeZoneInfo? timeZone = null) =>
        new ConditionRenderer(language, timeZone ?? TimeZoneInfo.Local).Claims(claims, document);

    private string Claims(ListingClaims claims, ConditionDocument d)
    {
        var lines = new List<string>();
        if (IsSample(d)) lines.Add(Label("sample"));
        lines.Add("【" + Label("claims.title") + "】"); // i18n-ok: symbol
        lines.Add(MeasuredLine(d));
        Add("cpu", claims.Cpu, [Value(d.Cpu.Name, Label("cpu"))], Eye(claims.Cpu, d.Cpu.Name.IsOk));
        var memory = ListingClaims.Installed(d.Memory) is { } installed ? MemoryBytes(installed) : Value(d.Memory.TotalBytes, Label("memory"), MemoryBytes);
        Add("memory", claims.Memory, [memory], claims.CheckMemory(d.Memory));
        // Each drive on its own line: a sum would hide that one of two is missing.
        var drives = d.Storage is { IsOk: true, Data: { } list }
            ? list.Select(s => GroupLine(Value(s.MediaType, Label("media"), EnumLabel), Value(s.CapacityBytes, Label("capacity"), Bytes),
                Value(s.Model, Label("model")))).DefaultIfEmpty(Label("none")).ToArray()
            : [Label("missing")];
        Add("storage", claims.Storage, drives, Eye(claims.Storage, d.Storage.IsOk));
        lines.Add("");
        lines.Add(Label("claims.note"));
        lines.Add(Label("disclaimer"));
        return string.Join('\n', lines);

        void Add(string part, string claimed, string[] measured, ClaimCheck check)
        {
            lines.Add("");
            lines.Add("■ " + Label(part) + (check == ClaimCheck.NotStated ? "" : ": " + Label("claims." + check switch
            {
                ClaimCheck.Same => "same", ClaimCheck.Different => "different", ClaimCheck.NotMeasured => "notMeasured", _ => "byEye"
            })));
            lines.Add("  " + Label("claims.listing") + ": " + (check == ClaimCheck.NotStated ? Label("claims.notStated") : claimed.Trim()));
            lines.AddRange(measured.Select(m => "  " + Label("claims.measured") + ": " + m));
        }

        static ClaimCheck Eye(string claimed, bool measured) =>
            string.IsNullOrWhiteSpace(claimed) ? ClaimCheck.NotStated : measured ? ClaimCheck.ByEye : ClaimCheck.NotMeasured;
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PcMieru.Core.Resale;

/// <summary>What the buyer typed from a listing page (docs/SPEC-RESALE.md §7.1). It is no measurement, so it never enters a pcm-condition/1 document.</summary>
public sealed partial record ListingClaims(string Cpu = "", string Memory = "", string Storage = "")
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Cpu) && string.IsNullOrWhiteSpace(Memory) && string.IsNullOrWhiteSpace(Storage);

    /// <summary>Only the installed memory is judged. A CPU name and the drives are written in too many ways to call them equal or different.</summary>
    public ClaimCheck CheckMemory(ConditionMemory measured)
    {
        if (string.IsNullOrWhiteSpace(Memory)) return ClaimCheck.NotStated;
        if (Installed(measured) is { } installed)
        {
            return Bytes(Memory) is not { } claimed ? ClaimCheck.ByEye : claimed == installed ? ClaimCheck.Same : ClaimCheck.Different;
        }
        return measured.TotalBytes.IsOk ? ClaimCheck.ByEye : ClaimCheck.NotMeasured;
    }

    /// <summary>The sum of the modules. The total alone may be what the system can use, which is less than what is installed.</summary>
    public static long? Installed(ConditionMemory memory)
    {
        if (!memory.Modules.IsOk || memory.Modules.Data is not { Length: > 0 } modules || modules.Any(m => !m.CapacityBytes.IsOk)) return null;
        var sum = modules.Sum(m => m.CapacityBytes.Data);
        // Firmware that lists fewer modules than the system can use did not list them all.
        return memory.TotalBytes.IsOk && memory.TotalBytes.Data > sum ? null : sum;
    }

    private static long? Bytes(string text)
    {
        // Full-width digits and letters are common in Japanese listings. "8GB x 2" and other forms are left to the reader.
        var match = Size().Match(text.Normalize(NormalizationForm.FormKC));
        return match.Success && decimal.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size) && size > 0
            ? (long)(size * 1073741824m) : null;
    }

    [GeneratedRegex(@"^\s*([0-9]{1,5}(?:\.[0-9]{1,2})?)\s*(?:GB|GiB|G)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Size();
}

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
            lines.Add("■ " + Label(part) + (check == ClaimCheck.NotStated ? "" : ": " + Label("claims." + check switch // i18n-ok: symbol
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

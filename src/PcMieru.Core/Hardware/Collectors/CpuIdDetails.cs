using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using static PcMieru.Core.Hardware.Model.StaticPartField;

namespace PcMieru.Core.Hardware.Collectors;

internal readonly record struct CpuIdRegisters(uint Eax, uint Ebx = 0, uint Ecx = 0, uint Edx = 0)
{
    public static CpuIdRegisters? Read(uint leaf, uint subleaf)
    {
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X86 or Architecture.X64))
        {
            return null;
        }

        // On .NET 10 CpuId uses a native runtime call, even when the JIT disables x86 intrinsics.
        var r = X86Base.CpuId(unchecked((int)leaf), unchecked((int)subleaf));
        return new CpuIdRegisters(unchecked((uint)r.Eax), unchecked((uint)r.Ebx), unchecked((uint)r.Ecx), unchecked((uint)r.Edx));
    }

    internal static (int Family, int Model, int Stepping) DecodeSignature(uint eax)
    {
        var baseFamily = (int)((eax >> 8) & 0xF);
        var family = baseFamily == 0xF ? baseFamily + (int)((eax >> 20) & 0xFF) : baseFamily;
        var model = (int)((eax >> 4) & 0xF);
        if (baseFamily is 0x6 or 0xF)
        {
            model |= (int)((eax >> 12) & 0xF0);
        }

        return (family, model, (int)(eax & 0xF));
    }
}

/// <summary>Bounds CPUID reads by the advertised basic and extended maxima.</summary>
internal sealed class CpuIdDetails(Func<uint, uint, CpuIdRegisters?> read)
{
    private const string Cpuid = "cpuid";
    private const string XState = "cpuid + winapi:GetEnabledXStateFeatures";
    private const string WindowsFeatures = "cpuid + winapi:IsProcessorFeaturePresent";
    private const string Runtime = ".NET intrinsics";
    private const ulong AvxMask = 0x06;
    private const ulong Avx512Mask = 0xE6;
    private const uint Extended = 0x80000000;
    private readonly Dictionary<(uint Leaf, uint Subleaf), CpuIdRegisters?> _leaves = new();

    internal CpuIdRegisters? Leaf(uint leaf, uint subleaf = 0)
    {
        var root = leaf >= Extended ? Extended : 0u;
        var maximum = Read(root, 0)?.Eax;
        if (maximum is null || leaf > maximum || (root == 0 && maximum >= 0x40000000))
        {
            return null;
        }

        if (leaf == 7 && subleaf != 0 && (Read(7, 0)?.Eax is not { } maxSubleaf || subleaf > maxSubleaf))
        {
            return null;
        }

        return Read(leaf, subleaf);
    }

    private CpuIdRegisters? Read(uint leaf, uint subleaf)
    {
        if (!_leaves.TryGetValue((leaf, subleaf), out var registers))
        {
            _leaves[(leaf, subleaf)] = registers = read(leaf, subleaf);
        }

        return registers;
    }

    internal string? Vendor() => Leaf(0) is { } r ? DecodeText(r.Ebx, r.Edx, r.Ecx) : null;

    private string? Brand()
    {
        if (Leaf(Extended + 2) is not { } a || Leaf(Extended + 3) is not { } b || Leaf(Extended + 4) is not { } c)
        {
            return null;
        }

        return DecodeText(a.Eax, a.Ebx, a.Ecx, a.Edx, b.Eax, b.Ebx, b.Ecx, b.Edx, c.Eax, c.Ebx, c.Ecx, c.Edx);
    }

    private static string? DecodeText(params uint[] words)
    {
        var text = Encoding.ASCII.GetString(System.Runtime.InteropServices.MemoryMarshal.AsBytes(words.AsSpan())).Trim('\0', ' ');
        return text.Length > 0 && text.All(c => c is >= ' ' and <= '~') ? text : null;
    }

    internal void AddIdentity(List<StaticPartField> fields, bool singlePackage)
    {
        var vendor = Vendor();
        var brand = Brand();
        var signature = Leaf(1) is { Eax: not 0 } r ? CpuIdRegisters.DecodeSignature(r.Eax) : ((int Family, int Model, int Stepping)?)null;
        fields.Add(From("vendor", Probe.Text(Cpuid, vendor switch { "GenuineIntel" => "Intel", "AuthenticAMD" => "AMD", _ => vendor })));
        fields.Add(From("name", Probe.Text(Cpuid, brand)));
        fields.Add(From("family", ValueOrMissing(signature?.Family, Cpuid)));
        fields.Add(From("model", ValueOrMissing(signature?.Model, Cpuid)));
        fields.Add(From("stepping", ValueOrMissing(signature?.Stepping, Cpuid)));

        var virtualCpu = Leaf(1) is { } leaf1 && Bit(leaf1.Ecx, 31) && !IsHyperVRootPartition();
        var entry = singlePackage && !virtualCpu && signature is { } s
            ? Generations.FirstOrDefault(e => e.Vendor == vendor && e.Family == s.Family && e.Model == s.Model
                && (e.Stepping is null || e.Stepping == s.Stepping))
            : null;
        var generation = entry is not null && (entry.Product is null || HasProduct(brand, entry.Product)) ? entry.Generation : null;
        var unresolved = virtualCpu ? "virtual CPU reports cannot be verified" : "CPUID does not uniquely identify a documented CPU generation";
        fields.Add(From("cpuGeneration", Probe.Text("cpuid + published CPU identification", generation, unresolved)));
        fields.Add(From("microarchitecture", Probe.Text("cpuid + published CPU identification", entry?.Architecture, unresolved)));

        static bool HasProduct(string? brand, string product) =>
            brand?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(product, StringComparer.OrdinalIgnoreCase) == true;
    }

    private bool IsHyperVRootPartition()
    {
        const uint vendorLeaf = 0x40000000;
        const uint featuresLeaf = 0x40000003;
        const uint recommendationsLeaf = 0x40000004;
        // TLFS: vendor words are EBX, ECX, EDX. CreatePartitions is privilege 32 (EBX bit 0).
        // TLFS Implementation Recommendations: 0x40000004:EAX[12] indicates nesting within a Hyper-V partition.
        // https://learn.microsoft.com/en-us/virtualization/hyper-v-on-windows/tlfs/feature-discovery#implementation-recommendations---0x40000004
        return Read(vendorLeaf, 0) is { Eax: >= recommendationsLeaf and <= 0x400000FF } vendor
            && DecodeText(vendor.Ebx, vendor.Ecx, vendor.Edx) == "Microsoft Hv"
            && Read(featuresLeaf, 0) is { } features && Bit(features.Ebx, 0)
            && Read(recommendationsLeaf, 0) is { } recommendations && !Bit(recommendations.Eax, 12);
    }

    private sealed record GenerationEntry(string Vendor, int Family, int Model, int? Stepping, string? Product, string Generation, string Architecture);

    private static readonly GenerationEntry[] Generations =
    [
        // Intel lists signature 90672 and both core architectures for Alder Lake S.
        // https://www.intel.com/content/dam/develop/public/us/en/include/software-security/affected-processors-2025tab-april2025.html
        new("GenuineIntel", 0x06, 0x97, 2, "i9-12900K", "Alder Lake / Intel Core 12th Gen", "Golden Cove / Gracemont"),
        // LLVM identifies the family/model as Zen 4. Confirm the specific desktop generation with the product token.
        // https://llvm.googlesource.com/llvm-project/+/02e4186d0b3508e79d78b0ec844518b13a3fe9ea/compiler-rt/lib/builtins/cpu_model/x86.c
        // https://www.amd.com/en/products/processors/desktops/ryzen/7000-series/amd-ryzen-9-7950x.html
        new("AuthenticAMD", 0x19, 0x61, null, "7950X", "Raphael / Ryzen 7000", "Zen 4"),
    ];

    internal void AddFrequencies(List<StaticPartField> fields, bool singlePackage)
    {
        // Intel CPUID.16H exposes processor base, maximum and bus/reference frequencies in MHz.
        var r = singlePackage && Vendor() == "GenuineIntel" ? Leaf(0x16) : null;
        fields.Add(From("cpuidBaseMhz", Mhz(r?.Eax)));
        fields.Add(From("cpuidMaxMhz", Mhz(r?.Ebx)));
        fields.Add(From("cpuidReferenceMhz", Mhz(r?.Ecx)));

        static Value<int> Mhz(uint? word) =>
            ValueOrMissing<int>(word is { } n && (n & 0xFFFF) != 0 ? (int)(n & 0xFFFF) : null, "cpuid:leaf16h");
    }

    internal IReadOnlyList<StaticPartSection> Instructions(
        Func<uint, Value<bool>> windowsFeature, Func<Value<ulong>> enabledXState, Func<string, bool> runtime)
    {
        var cpuid = new List<StaticPartField>();
        var windows = new List<StaticPartField>();
        var process = new List<StaticPartField>();
        Value<ulong>? state = null;

        foreach (var f in Features)
        {
            var r = Leaf(f.Leaf, f.Subleaf);
            var bits = f.Register switch { 'a' => r?.Eax, 'b' => r?.Ebx, 'c' => r?.Ecx, _ => r?.Edx };
            var reported = ValueOrMissing(bits is { } word ? Bit(word, f.BitIndex) : (bool?)null, Cpuid);
            cpuid.Add(From(f.Name, reported));
            windows.Add(From(f.Name, Usable(f, reported)));
            process.Add(From(f.Name, Value.Ok(runtime(f.Name), Runtime)));
        }

        return [new("isaCpu", "isaCpu", cpuid), new("isaOs", "isaOs", windows), new("isaProcess", "isaProcess", process)];

        Value<bool> Usable(Feature f, Value<bool> reported)
        {
            var source = f.WindowsFlag != 0 ? WindowsFeatures : f.Mask != 0 ? XState : Cpuid;
            if (!reported.IsOk)
            {
                return Value.Unsupported<bool>(source, "required CPUID leaf was not exposed");
            }

            if (!reported.Data)
            {
                return Value.Ok(false, source);
            }

            if (f.WindowsFlag != 0)
            {
                return windowsFeature(f.WindowsFlag) with { Source = source };
            }

            if (f.Mask == 0)
            {
                // Scalar/general-purpose instructions require no additional Windows extended state.
                return Value.Ok(true, source);
            }

            if (Leaf(1) is not { } leaf1)
            {
                return Value.Unsupported<bool>(source, "required CPUID leaf was not exposed");
            }

            if (!Bit(leaf1.Ecx, 27) || !Bit(leaf1.Ecx, 28))
            {
                return Value.Ok(false, source);
            }

            if (f.RequiresAvx512F && Leaf(7) is { } leaf7 && !Bit(leaf7.Ebx, 16))
            {
                return Value.Ok(false, source);
            }

            var enabled = state ??= enabledXState();
            return new Value<bool>(enabled.IsOk && (enabled.Data & f.Mask) == f.Mask, enabled.Status, source, enabled.Detail);
        }
    }

    private static bool Bit(uint word, int bit) => (word & (1u << bit)) != 0;
    private static Value<T> ValueOrMissing<T>(T? value, string source) where T : struct =>
        value is { } v ? Value.Ok(v, source) : Value.Unsupported<T>(source, "not reported");

    internal sealed record ReportedCache(int Level, int Type, long SizeBytes, int LineBytes, string Source);

    /// <summary>Geometry of the executing CPU's cache. The leaf cannot identify all Windows groups or cache instances.</summary>
    internal IReadOnlyList<ReportedCache> ReadCacheGeometry()
    {
        var leaf = Vendor() switch
        {
            "GenuineIntel" => 4u,
            "AuthenticAMD" when Leaf(Extended + 1) is { } r && Bit(r.Ecx, 22) => 0x8000001Du,
            _ => 0u,
        };
        var caches = new List<ReportedCache>();
        if (leaf == 0)
        {
            return caches;
        }

        var source = leaf == 4 ? "cpuid:leaf04h" : "cpuid:leaf8000001Dh";
        // Both deterministic leaves terminate at type zero. Bound a malformed table as well.
        for (uint subleaf = 0; subleaf < 32 && Leaf(leaf, subleaf) is { } r; subleaf++)
        {
            var type = (int)(r.Eax & 0x1F);
            if (type == 0)
            {
                break;
            }

            var level = (int)((r.Eax >> 5) & 7);
            var line = (int)(r.Ebx & 0xFFF) + 1;
            var partitions = ((r.Ebx >> 12) & 0x3FF) + 1;
            var ways = (r.Ebx >> 22) + 1;
            var size = (UInt128)(uint)line * partitions * ways * ((ulong)r.Ecx + 1);
            if (type <= 3 && level > 0 && size <= (UInt128)long.MaxValue)
            {
                // CPUID: data=1, instruction=2, unified=3. Windows: unified=0, instruction=1, data=2.
                caches.Add(new ReportedCache(level, 3 - type, (long)size, line, source));
            }
        }

        return caches;
    }

    private sealed record Feature(string Name, uint Leaf, char Register, int BitIndex, uint WindowsFlag = 0,
        ulong Mask = 0, uint Subleaf = 0, bool RequiresAvx512F = false);

    // Intel SDM Vol. 2 CPUID and AMD APM; PF_* IDs are from IsProcessorFeaturePresent.
    private static readonly Feature[] Features =
    [
        new("SSE", 1, 'd', 25, 6),
        new("SSE2", 1, 'd', 26, 10),
        new("SSE3", 1, 'c', 0, 13),
        new("SSSE3", 1, 'c', 9, 36),
        new("SSE4.1", 1, 'c', 19, 37),
        new("SSE4.2", 1, 'c', 20, 38),
        new("POPCNT", 1, 'c', 23),
        new("LZCNT", Extended + 1, 'c', 5),
        new("BMI1", 7, 'b', 3),
        new("BMI2", 7, 'b', 8),
        new("PCLMULQDQ", 1, 'c', 1, 10),
        new("AES-NI", 1, 'c', 25, 10),
        new("AVX", 1, 'c', 28, Mask: AvxMask),
        new("AVX2", 7, 'b', 5, Mask: AvxMask),
        new("FMA3", 1, 'c', 12, Mask: AvxMask),
        new("AVX-VNNI", 7, 'a', 4, Mask: AvxMask, Subleaf: 1),
        new("AVX-512F", 7, 'b', 16, Mask: Avx512Mask),
        new("AVX-512BW", 7, 'b', 30, Mask: Avx512Mask, RequiresAvx512F: true),
        new("AVX-512CD", 7, 'b', 28, Mask: Avx512Mask, RequiresAvx512F: true),
        new("AVX-512DQ", 7, 'b', 17, Mask: Avx512Mask, RequiresAvx512F: true),
        new("AVX-512VL", 7, 'b', 31, Mask: Avx512Mask, RequiresAvx512F: true),
        new("AVX-512VBMI", 7, 'c', 1, Mask: Avx512Mask, RequiresAvx512F: true),
    ];

    internal static bool RuntimeSupports(string name) => name switch
    {
        "SSE" => Sse.IsSupported,
        "SSE2" => Sse2.IsSupported,
        "SSE3" => Sse3.IsSupported,
        "SSSE3" => Ssse3.IsSupported,
        "SSE4.1" => Sse41.IsSupported,
        "SSE4.2" => Sse42.IsSupported,
        "POPCNT" => Popcnt.IsSupported,
        "LZCNT" => Lzcnt.IsSupported,
        "BMI1" => Bmi1.IsSupported,
        "BMI2" => Bmi2.IsSupported,
        "PCLMULQDQ" => Pclmulqdq.IsSupported,
        "AES-NI" => Aes.IsSupported,
        "AVX" => Avx.IsSupported,
        "AVX2" => Avx2.IsSupported,
        "FMA3" => Fma.IsSupported,
        "AVX-VNNI" => AvxVnni.IsSupported,
        "AVX-512F" => Avx512F.IsSupported,
        "AVX-512BW" => Avx512BW.IsSupported,
        "AVX-512CD" => Avx512CD.IsSupported,
        "AVX-512DQ" => Avx512DQ.IsSupported,
        "AVX-512VL" => Avx512F.VL.IsSupported,
        "AVX-512VBMI" => Avx512Vbmi.IsSupported,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    internal static Value<bool> ReadWindowsFeature(uint feature) =>
        Probe.OfStruct("winapi:IsProcessorFeaturePresent", () => (bool?)Kernel32.IsProcessorFeaturePresent(feature));

    internal static Value<ulong> ReadXState() =>
        Probe.OfStruct("winapi:GetEnabledXStateFeatures", () => (ulong?)Kernel32.GetEnabledXStateFeatures());
}

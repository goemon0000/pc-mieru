using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using PcMieru.Core.Hardware.Collectors;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Hardware.Native;
using PcMieru.Core.Hardware.Smbios;

namespace PcMieru.Core.Tests.Hardware;

public class CpuStaticDetailsTests
{
    [Fact]
    public void Alder_Lake_signature_and_nominal_clocks_are_read_from_their_own_leaf()
    {
        var cpuid = Fixture("GenuineIntel", 0x90672, "Intel Core i9-12900K", 0x16);
        var details = Build(cpuid);
        Assert.Equal("Alder Lake / Intel Core 12th Gen", Field(details.Fields, "cpuGeneration").Data?.Text);
        Assert.Equal("Golden Cove / Gracemont", Field(details.Fields, "microarchitecture").Data?.Text);
        Assert.Equal(6, Field(details.Fields, "family").Data?.Int32);
        Assert.Equal(0x97, Field(details.Fields, "model").Data?.Int32);
        Assert.Equal(3200, Field(details.Fields, "cpuidBaseMhz").Data?.Int32);
        Assert.Equal(5200, Field(details.Fields, "cpuidMaxMhz").Data?.Int32);
        Assert.Equal(100, Field(details.Fields, "cpuidReferenceMhz").Data?.Int32);
        Assert.Equal(ValueStatus.Unsupported, Field(details.Fields, "smbiosExternalMhz").Status);
    }

    [Fact]
    public void Raphael_uses_AMD_signature_and_a_documented_product()
    {
        var details = Build(Fixture("AuthenticAMD", 0xA60F12, "AMD Ryzen 9 7950X 16-Core Processor", 0x16));
        Assert.Equal("Raphael / Ryzen 7000", Field(details.Fields, "cpuGeneration").Data?.Text);
        Assert.Equal("Zen 4", Field(details.Fields, "microarchitecture").Data?.Text);
        Assert.Equal(0x19, Field(details.Fields, "family").Data?.Int32);
        Assert.Equal(0x61, Field(details.Fields, "model").Data?.Int32);
        Assert.Equal(ValueStatus.Unsupported, Field(details.Fields, "cpuidReferenceMhz").Status);

        var other = Build(Fixture("AuthenticAMD", 0xA60F12, "AMD Ryzen 9 7945HX", 7));
        Assert.Equal(ValueStatus.Unsupported, Field(other.Fields, "cpuGeneration").Status);
        Assert.Equal("Zen 4", Field(other.Fields, "microarchitecture").Data?.Text);
    }

    [Fact]
    public void VM_with_hidden_leaves_never_reads_beyond_either_maximum()
    {
        var cpuid = new CpuIdDetails((leaf, subleaf) => (leaf, subleaf) switch
        {
            (0, 0) => new CpuIdRegisters(1, 0x756E6547, 0x6C65746E, 0x49656E69),
            (1, 0) => new CpuIdRegisters(0x90672, Ecx: 1u << 31),
            (0x40000000, 0) => null,
            (0x80000000, 0) => new CpuIdRegisters(0x80000000),
            _ => throw new InvalidOperationException($"unadvertised leaf {leaf:X}:{subleaf} was queried"),
        });
        var details = Build(cpuid);
        Assert.Equal(ValueStatus.Unsupported, Field(details.Fields, "name").Status);
        Assert.Equal(ValueStatus.Unsupported, Field(details.Fields, "cpuGeneration").Status);
        Assert.Equal(ValueStatus.Unsupported, Instruction(details, "isaCpu", "AVX2").Status);
        Assert.Equal(ValueStatus.Unsupported, Instruction(details, "isaOs", "AVX2").Status);
        Assert.Equal(false, Instruction(details, "isaOs", "AVX").Data?.Boolean);
    }

    [Fact]
    public void VM_cannot_verify_generation_even_with_a_matching_signature_and_brand()
    {
        var details = Build(Fixture("GenuineIntel", 0x90672, "Intel Core i9-12900K", 7, hypervisor: true));
        foreach (var key in new[] { "cpuGeneration", "microarchitecture" })
        {
            var field = Field(details.Fields, key);
            Assert.Equal(ValueStatus.Unsupported, field.Status);
            Assert.Equal("virtual CPU reports cannot be verified", field.Detail);
        }

        Assert.Equal(6, Field(details.Fields, "family").Data?.Int32);
        Assert.Equal(0x97, Field(details.Fields, "model").Data?.Int32);
        Assert.Equal(2, Field(details.Fields, "stepping").Data?.Int32);
    }

    [Theory]
    [InlineData(0x40000005u, 1u, "Microsoft Hv", true)]
    [InlineData(0x40000005u, 2u, "Microsoft Hv", false)]
    [InlineData(0x40000002u, 1u, "Microsoft Hv", false)]
    [InlineData(0x40000005u, 1u, "VMwareVMware", false)]
    public void Hyper_V_only_trusts_a_partition_with_CreatePartitions(uint maximum, uint privileges, string vendor, bool root)
    {
        var vendorBytes = Encoding.ASCII.GetBytes(vendor);
        var details = Build(Fixture("GenuineIntel", 0x90672, "Intel Core i9-12900K", 7, hypervisor: true,
            hypervisorLeaf: leaf => leaf switch
            {
                0x40000000 => new CpuIdRegisters(maximum, BitConverter.ToUInt32(vendorBytes, 0),
                    BitConverter.ToUInt32(vendorBytes, 4), BitConverter.ToUInt32(vendorBytes, 8)),
                0x40000003 when maximum >= leaf && vendor == "Microsoft Hv" => new CpuIdRegisters(0, Ebx: privileges),
                0x40000004 when maximum >= leaf && vendor == "Microsoft Hv" => new CpuIdRegisters(0),
                _ => throw new InvalidOperationException($"unexpected hypervisor leaf {leaf:X}"),
            }));
        var generation = Field(details.Fields, "cpuGeneration");
        var architecture = Field(details.Fields, "microarchitecture");
        if (root)
        {
            Assert.Equal(ValueStatus.Ok, generation.Status);
            Assert.Equal(ValueStatus.Ok, architecture.Status);
            Assert.Equal("Alder Lake / Intel Core 12th Gen", generation.Data?.Text);
            Assert.Equal("Golden Cove / Gracemont", architecture.Data?.Text);
        }
        else
        {
            Assert.Equal(ValueStatus.Unsupported, generation.Status);
            Assert.Equal(ValueStatus.Unsupported, architecture.Status);
            Assert.Equal("virtual CPU reports cannot be verified", generation.Detail);
            Assert.Equal(generation.Detail, architecture.Detail);
        }
    }

    [Theory]
    [InlineData(0x40000005u, 1u << 12)]
    [InlineData(0x40000003u, null)]
    [InlineData(0x40000005u, null)]
    public void Hyper_V_CreatePartitions_requires_a_reported_non_nested_hypervisor(uint maximum, uint? recommendations)
    {
        var details = Build(Fixture("GenuineIntel", 0x90672, "Intel Core i9-12900K", 7, hypervisor: true,
            hypervisorLeaf: leaf => leaf switch
            {
                0x40000000 => new CpuIdRegisters(maximum, 0x7263694D, 0x666F736F, 0x76482074),
                0x40000003 => new CpuIdRegisters(0, Ebx: 1),
                0x40000004 when maximum >= leaf => recommendations is { } eax ? new CpuIdRegisters(eax) : null,
                _ => throw new InvalidOperationException($"unexpected hypervisor leaf {leaf:X}"),
            }));

        foreach (var key in new[] { "cpuGeneration", "microarchitecture" })
        {
            var field = Field(details.Fields, key);
            Assert.Equal(ValueStatus.Unsupported, field.Status);
            Assert.Equal("virtual CPU reports cannot be verified", field.Detail);
        }
    }

    [Fact]
    public void Disabling_intrinsics_does_not_hide_CPU_or_Windows_instruction_support()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture is not (Architecture.X86 or Architecture.X64))
        {
            return;
        }

        const string setting = "DOTNET_EnableHWIntrinsic";
        if (Environment.GetEnvironmentVariable(setting) != "0")
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet");
            start.ArgumentList.Add("vstest");
            start.ArgumentList.Add(typeof(CpuStaticDetailsTests).Assembly.Location);
            start.ArgumentList.Add($"/TestCaseFilter:FullyQualifiedName={typeof(CpuStaticDetailsTests).FullName}.{nameof(Disabling_intrinsics_does_not_hide_CPU_or_Windows_instruction_support)}");
            start.ArgumentList.Add("/Logger:console;verbosity=normal");
            start.Environment[setting] = "0";
            var child = BoundedProcess.Run(start);
            Assert.True(child.ExitCode == 0, child.Output);
            Assert.Contains(nameof(Disabling_intrinsics_does_not_hide_CPU_or_Windows_instruction_support), child.Output, StringComparison.Ordinal);
            return;
        }

        Assert.False(X86Base.IsSupported);
        var details = CpuStaticDetails.Read(Value.Unsupported<SmbiosTable>("test", "fixture"));
        Assert.Equal(ValueStatus.Ok, Field(details.Fields, "vendor").Status);
        Assert.Equal(true, Instruction(details, "isaCpu", "SSE2").Data?.Boolean);
        Assert.Equal(true, Instruction(details, "isaOs", "SSE2").Data?.Boolean);
        Assert.Equal(false, Instruction(details, "isaProcess", "SSE2").Data?.Boolean);
        if (Kernel32.IsProcessorFeaturePresent(40)) // PF_AVX2_INSTRUCTIONS_AVAILABLE
        {
            Assert.Equal(true, Instruction(details, "isaCpu", "AVX2").Data?.Boolean);
            Assert.Equal(true, Instruction(details, "isaOs", "AVX2").Data?.Boolean);
        }

        Assert.Equal(false, Instruction(details, "isaProcess", "AVX2").Data?.Boolean);
    }

    [Fact]
    public void CPUID_Windows_and_process_flags_are_independent()
    {
        var cpuid = Fixture("GenuineIntel", 0x90672, "Intel Core i9-12900K", 7);
        var details = Build(cpuid, xstate: Value.Ok(0x06UL, "test"));
        Assert.Equal(true, Instruction(details, "isaCpu", "SSE4.2").Data?.Boolean);
        Assert.Equal(false, Instruction(details, "isaOs", "SSE4.2").Data?.Boolean);
        Assert.Equal(true, Instruction(details, "isaOs", "AVX2").Data?.Boolean);
        Assert.Equal(false, Instruction(details, "isaProcess", "AVX2").Data?.Boolean);
        Assert.Equal(true, Instruction(details, "isaCpu", "AVX-512F").Data?.Boolean);
        Assert.Equal(false, Instruction(details, "isaOs", "AVX-512F").Data?.Boolean);
        Assert.Equal(ValueStatus.Unsupported, Instruction(details, "isaCpu", "AVX-VNNI").Status);
        var denied = Build(cpuid, xstate: Value.Denied<ulong>("test", "access denied"));
        Assert.Equal(ValueStatus.Denied, Instruction(denied, "isaOs", "AVX2").Status);
        Assert.Null(Instruction(denied, "isaOs", "AVX2").Data);
        Assert.Equal(true, Instruction(Build(cpuid, Value.Ok(0xE6UL, "test")), "isaOs", "AVX-512F").Data?.Boolean);
    }

    [Fact]
    public void Cache_instances_are_counted_once_and_preserve_group_and_processor_numbers()
    {
        var buffer = new byte[72];
        Write(0, 2); // RelationCache
        Write(4, buffer.Length);
        buffer[8] = 3;
        buffer[10] = 64;
        Write(12, 32 * 1024 * 1024);
        buffer[38] = 2;
        Write(40, 0x0003);
        Write(56, 0x00C0);
        buffer[64] = 1;
        var parsed = CpuTopology.Parse(buffer, includeAffinities: true);
        var details = Build(Fixture("GenuineIntel", 0x90672, "Intel Core i9-12900K", 7), topology: parsed);
        var l3 = Assert.Single(details.Sections, s => s.Id == "l3Static");
        Assert.Equal(32L * 1024 * 1024, Field(details.Fields, "l3StaticBytes").Data?.Int64);
        Assert.Equal(64, Field(l3.Fields, "cacheLineBytes").Data?.Int32);
        Assert.Equal("0:0-1, 1:6-7", Field(l3.Fields, "cacheSharing").Data?.Text);
        Assert.Equal(ValueStatus.Unsupported, Field(details.Fields, "l1DataBytes").Status);

        buffer[38] = 3;
        var truncated = CpuTopology.Parse(buffer, includeAffinities: true);
        Assert.Empty(Assert.Single(truncated.CacheInstances!).Affinities);

        void Write(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), value);
    }

    [Fact]
    public void Deterministic_cache_fallback_gives_geometry_without_inventing_sharing_or_a_system_total()
    {
        var cpuid = new CpuIdDetails((leaf, subleaf) => (leaf, subleaf) switch
        {
            (0, 0) => new CpuIdRegisters(4, 0x756E6547, 0x6C65746E, 0x49656E69),
            (1, 0) => new CpuIdRegisters(0x90672),
            (4, 0) => new CpuIdRegisters(0x21, (7u << 22) | 63, 63), // 8 ways, 64 B, 64 sets
            (4, 1) => new CpuIdRegisters(0),
            (0x80000000, 0) => new CpuIdRegisters(0x80000000),
            _ => throw new InvalidOperationException($"unadvertised leaf {leaf:X}:{subleaf} was queried"),
        });
        var details = Build(cpuid);
        var l1d = Assert.Single(details.Sections, s => s.Id == "l1Data");
        Assert.Equal(32768L, Field(l1d.Fields, "cacheSizeBytes").Data?.Int64);
        Assert.Equal(64, Field(l1d.Fields, "cacheLineBytes").Data?.Int32);
        Assert.Equal("cpuid:leaf04h", Field(l1d.Fields, "cacheLineBytes").Source);
        Assert.Equal(ValueStatus.Unsupported, Field(l1d.Fields, "cacheSharing").Status);
        Assert.Equal(ValueStatus.Unsupported, Field(details.Fields, "l1DataBytes").Status);
    }

    private static Value<StaticPartData> Field(IReadOnlyList<StaticPartField> fields, string key) => Assert.Single(fields, f => f.Key == key).Value;
    private static Value<StaticPartData> Instruction(StaticPartDetails details, string section, string key) =>
        Field(Assert.Single(details.Sections, s => s.Id == section).Fields, key);

    private static StaticPartDetails Build(CpuIdDetails cpuid, Value<ulong>? xstate = null, CpuTopology? topology = null) =>
        CpuStaticDetails.Build(cpuid, Value.Ok(topology ?? new CpuTopology(8, 16, 1, 1, 1, 8, new Dictionary<int, int>(), []), "test"),
            Value.Ok(SmbiosTable.ParseStructures([], 3, 8), "test"), _ => Value.Ok(false, "test"),
            () => xstate ?? Value.Ok(0UL, "test"), _ => false);

    private static CpuIdDetails Fixture(string vendor, uint signature, string model, uint max, bool hypervisor = false,
        Func<uint, CpuIdRegisters?>? hypervisorLeaf = null)
    {
        var id = Encoding.ASCII.GetBytes(vendor);
        var brand = Encoding.ASCII.GetBytes(model.PadRight(48));
        return new CpuIdDetails((leaf, subleaf) => (leaf, subleaf) switch
        {
            (0, 0) => new CpuIdRegisters(max, Read(id, 0), Read(id, 8), Read(id, 4)),
            (1, 0) => new CpuIdRegisters(signature, Ecx: (1u << 20) | (1u << 27) | (1u << 28) | (hypervisor ? 1u << 31 : 0)),
            (4, 0) => new CpuIdRegisters(0),
            (7, 0) => new CpuIdRegisters(0, Ebx: (1u << 5) | (1u << 16)),
            (0x16, 0) when max >= 0x16 => new CpuIdRegisters(3200, 5200, 100),
            (>= 0x40000000 and <= 0x400000FF, 0) when hypervisor => hypervisorLeaf?.Invoke(leaf),
            (0x80000000, 0) => new CpuIdRegisters(0x80000004),
            (0x80000001, 0) => new CpuIdRegisters(0),
            (>= 0x80000002 and <= 0x80000004, 0) => BrandLeaf((int)(leaf - 0x80000002) * 16),
            _ => throw new InvalidOperationException($"unadvertised leaf {leaf:X}:{subleaf} was queried"),
        });

        CpuIdRegisters BrandLeaf(int offset) =>
            new(Read(brand, offset), Read(brand, offset + 4), Read(brand, offset + 8), Read(brand, offset + 12));
        static uint Read(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    }
}

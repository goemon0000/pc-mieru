using PcMieru.Checks.Tests.Run;

namespace PcMieru.Checks.Tests.Load;

/// <summary>
/// The release gate of the GPU load check (DESIGN-D §2) and the contract that was there before the check itself was. The gate is a compile-time
/// constant: this file is the one place that pins its value, so changing it is a visible change of two lines (the constant and the
/// assertion), never a side effect of something else. The closed path stays covered through <see cref="CheckRunner.ForGate"/>. None of these
/// tests creates a D3D device or opens NVML.
/// </summary>
public sealed class GpuReleaseGateTests
{
    private static readonly string[] GpuItemIds =
    [
        "gpu.safety", "gpu.adapter", "gpu.duration", "gpu.batches", "gpu.checked_values", "gpu.compute_errors",
        "gpu.start_temperature", "gpu.peak_temperature", "gpu.throughput", "gpu.steadiness", "gpu.variation",
    ];

    private static readonly CheckEvidenceCode[] GpuCodes =
    [
        CheckEvidenceCode.GpuTargetUnavailable, CheckEvidenceCode.GpuTargetMismatch, CheckEvidenceCode.GpuStartHot, CheckEvidenceCode.GpuThermalStop,
        CheckEvidenceCode.GpuTemperatureUnavailable, CheckEvidenceCode.GpuDeviceLost, CheckEvidenceCode.GpuDeviceTimeout,
    ];

    // ---- the gate ----

    [Fact]
    public void The_gpu_load_gate_is_open_in_this_build()
    {
        // The pin. It was closed until the real-machine trial of DESIGN-D §6; it was opened, with v0.7.0, after that trial of 2026-11-29.
        // Changing the gate again changes this line and CheckFeatures.GpuLoadEnabled together.
        Assert.True(CheckFeatures.GpuLoadEnabled);
        Assert.True(CheckFeatures.GpuLoadOpen);
        Assert.Contains(CheckKind.Gpu, CheckFeatures.OfferedKinds);
        Assert.Equal([CheckKind.System, CheckKind.Cpu, CheckKind.Memory, CheckKind.Storage, CheckKind.Gpu], CheckFeatures.OfferedKinds);
    }

    [Fact]
    public void The_public_runner_has_the_gpu_procedure_while_the_gate_is_open_and_building_it_touches_no_device()
    {
        // Only the registration is looked at. Nothing is run, so nothing here reaches NVML or a D3D device (the rig's factories throw when asked).
        using var rig = new RunRig();

        Assert.Contains(CheckKind.Gpu, new CheckRunner(rig.Services).SupportedKinds);
        Assert.Contains(CheckKind.Gpu, rig.Runner.SupportedKinds);
        Assert.Contains(CheckKind.Gpu, CheckRunner.ForGate(rig.Services, gpuOpen: true).SupportedKinds);
    }

    [Fact]
    public void A_runner_built_with_the_gate_closed_has_no_gpu_procedure_and_every_other_kind()
    {
        using var rig = new RunRig();

        var closed = CheckRunner.ForGate(rig.Services, gpuOpen: false);

        Assert.DoesNotContain(CheckKind.Gpu, closed.SupportedKinds);
        Assert.Equal(new[] { CheckKind.System, CheckKind.Cpu, CheckKind.Memory, CheckKind.Storage }.Order(), closed.SupportedKinds.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_the_gate_closed_a_direct_gpu_request_is_refused_before_a_run_id_the_history_or_a_device(bool withDuration)
    {
        // The closed path, kept through the runner built for a closed gate (the public runner has the procedure now, and a request to it would be
        // a real GPU run: this test must never send it one). The rig's session and hardware factories throw when asked, so any attempt to reach
        // a device would show up as another exception.
        using var rig = new RunRig();
        var closed = CheckRunner.ForGate(rig.Services, gpuOpen: false);
        var request = withDuration ? new CheckRequest(CheckKind.Gpu, TimeSpan.FromSeconds(30)) : new CheckRequest(CheckKind.Gpu);

        await Assert.ThrowsAsync<NotSupportedException>(() => closed.RunAsync(request, null, CancellationToken.None));

        Assert.Empty(rig.History.Saved);
        Assert.Equal(Kit.Id(1), rig.NextRunId()); // no run id was taken by the refused request
        Assert.Empty(Directory.Exists(rig.HistoryRoot) ? Directory.GetFiles(rig.HistoryRoot, "*.json", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public void A_runner_that_a_test_gives_a_gpu_procedure_has_it_through_the_internal_constructor()
    {
        // The internal constructor is the one injection point: the gate only decides what the public constructor registers.
        using var rig = new RunRig();
        var runner = new CheckRunner(rig.Services, [new FakeProcedure(CheckKind.Gpu, static (_, _) => Task.CompletedTask)]);

        Assert.Equal([CheckKind.Gpu], [.. runner.SupportedKinds]);
    }

    // ---- the contract that is already there ----

    [Fact]
    public void The_registry_has_the_eleven_gpu_rows_with_their_types_units_and_classes()
    {
        var specs = CheckItemRegistry.ForKind(CheckKind.Gpu).ToDictionary(static s => s.Id);

        Assert.Equal(GpuItemIds.Order(StringComparer.Ordinal), specs.Keys.Order(StringComparer.Ordinal));
        Assert.All(specs.Values, static s => Assert.Equal(SubjectKind.None, s.Subject)); // one adapter per run: nothing is repeated

        void Row(string id, CheckValueType type, string? unit, ItemClass cls)
        {
            Assert.Equal(type, specs[id].ValueType);
            Assert.Equal(unit, specs[id].Unit);
            Assert.Equal(cls, specs[id].Class);
        }

        Row("gpu.safety", CheckValueType.Bool, null, ItemClass.Judged);
        Row("gpu.adapter", CheckValueType.Text, null, ItemClass.Info);
        Row("gpu.duration", CheckValueType.Number, "s", ItemClass.Info);
        Row("gpu.batches", CheckValueType.Int, "count", ItemClass.Info);
        Row("gpu.checked_values", CheckValueType.Int, "count", ItemClass.Info);
        Row("gpu.compute_errors", CheckValueType.Int, "count", ItemClass.Judged);
        Row("gpu.start_temperature", CheckValueType.Int, "°C", ItemClass.Info);
        Row("gpu.peak_temperature", CheckValueType.Int, "°C", ItemClass.Judged);
        Row("gpu.throughput", CheckValueType.Number, "Giter/s", ItemClass.Info);
        Row("gpu.steadiness", CheckValueType.Number, "%", ItemClass.Judged);
        Row("gpu.variation", CheckValueType.Number, "%", ItemClass.Info);
    }

    [Fact]
    public void The_seven_gpu_reasons_are_placed_on_gpu_safety_and_nowhere_else()
    {
        foreach (var code in GpuCodes)
        {
            Assert.Equal(["gpu.safety"], CheckItemRegistry.RowsFor(code));
        }

        Assert.True(CheckItemRegistry.AllowsEvidenceCode("gpu.steadiness", CheckEvidenceCode.TooShort));
        Assert.True(CheckItemRegistry.AllowsEvidenceCode("gpu.compute_errors", CheckEvidenceCode.ComputeMismatch));
        Assert.False(CheckItemRegistry.AllowsEvidenceCode("gpu.safety", CheckEvidenceCode.ComputeMismatch));
        Assert.False(CheckItemRegistry.AllowsEvidenceCode("cpu.safety", CheckEvidenceCode.GpuThermalStop));
        Assert.False(CheckItemRegistry.AllowsEvidenceCode("gpu.peak_temperature", CheckEvidenceCode.GpuThermalStop));
    }

    [Fact]
    public void The_gpu_note_and_the_gpu_failure_code_are_known_to_the_writers()
    {
        Assert.Contains(CheckNotes.GpuShutdownUnconfirmed, CheckNotes.Known);
        Assert.Equal("gpu.shutdown_unconfirmed", CheckNotes.GpuShutdownUnconfirmed);
        Assert.Contains(CheckRunFailureCodes.GpuComputeFailed, CheckRunFailureCodes.All);
        Assert.Equal("gpu_compute_failed", CheckRunFailureCodes.GpuComputeFailed);
        Assert.True(SnakeCaseEnum<CheckKind>.TryParse("gpu", out var kind));
        Assert.Equal(CheckKind.Gpu, kind);
        Assert.True(SnakeCaseEnum<CheckSource>.TryParse("nvml", out var source));
        Assert.Equal(CheckSource.Nvml, source);
    }

    [Fact]
    public void A_duration_may_be_asked_of_a_gpu_request_and_not_of_a_storage_one()
    {
        Assert.Null(new CheckRequest(CheckKind.Gpu, TimeSpan.FromSeconds(30)).Problem);
        Assert.NotNull(new CheckRequest(CheckKind.Storage, TimeSpan.FromSeconds(30)).Problem);
    }

    // ---- saved gpu results are readable whatever the gate says ----

    [Fact]
    public async Task A_saved_gpu_result_is_read_by_run_id_and_in_the_generic_list_whatever_the_gate_says()
    {
        using var rig = new RunRig();
        var result = Samples.EveryId(CheckKind.Gpu);
        Assert.Equal(CheckKind.Gpu, result.Kind);
        Assert.Equal(11, result.Items.Count);

        var name = Kit.Put(rig.HistoryRoot, result);
        Assert.StartsWith("gpu-", name, StringComparison.Ordinal);

        var back = await rig.ReadBackAsync(result.RunId);
        Assert.NotNull(back);
        Assert.Equal(CheckKind.Gpu, back.Kind);
        Assert.Equal(result.Items.Select(static i => i.Id), back.Items.Select(static i => i.Id));

        var page = await CheckHistory.OpenReadOnly(rig.HistoryRoot).ListAsync(Kit.All, CancellationToken.None);
        var entry = Assert.Single(page.Entries);
        Assert.Equal(CheckKind.Gpu, entry.Kind);
        Assert.Equal(result.RunId, entry.RunId);
        Assert.Empty(page.Warnings);

        // The kind filter still names it for a reader that asks (the offer is a surface matter, not a storage one).
        var only = await CheckHistory.OpenReadOnly(rig.HistoryRoot).ListAsync(new CheckHistoryQuery(CheckKind.Gpu, null), CancellationToken.None);
        Assert.Single(only.Entries);
    }

    [Fact]
    public async Task The_v06_histories_of_the_other_kinds_still_read_next_to_a_gpu_one()
    {
        using var rig = new RunRig();
        foreach (var (_, sample) in Samples.All)
        {
            Kit.Put(rig.HistoryRoot, sample);
        }

        Kit.Put(rig.HistoryRoot, Samples.EveryId(CheckKind.Gpu));

        var page = await CheckHistory.OpenReadOnly(rig.HistoryRoot).ListAsync(Kit.All, CancellationToken.None);

        Assert.Equal(5, page.Entries.Count);
        Assert.Empty(page.Warnings);
        Assert.Equivalent(new[] { CheckKind.System, CheckKind.Cpu, CheckKind.Memory, CheckKind.Storage, CheckKind.Gpu }, page.Entries.Select(static e => e.Kind));
    }

    [Fact]
    public void A_gpu_check_outcome_that_is_judged_has_no_item_outside_the_registry()
    {
        // Every id of the gpu result is one the registry knows, and the validator accepts the all-ids sample as written.
        var result = Samples.EveryId(CheckKind.Gpu);

        Assert.All(result.Items, static i => Assert.True(CheckItemRegistry.IsKnown(i.Id)));
        Assert.Empty(CheckResultValidator.Validate(result));
    }
}

namespace PcMieru.Checks;

/// <summary>
/// The release gates of the checks (DESIGN-D §2). A gate is decided at compile time: there is no environment variable, registry value or command
/// line that opens one. Opening a gate is a one-line change of the constant here and of the test that pins it.
/// </summary>
public static class CheckFeatures
{
    /// <summary>
    /// Whether the GPU load check may be started and found. False until the real-machine check of DESIGN-D §6 is done. While it is false the
    /// default <see cref="CheckRunner"/> has no GPU procedure, the GUI makes no GPU control, <c>check gpu</c> is an unknown verb of the CLI and
    /// the MCP <c>get_check_history</c> neither lists nor accepts <c>gpu</c> as a kind. A saved gpu result is still read, by runId and in the
    /// generic list, whatever this is.
    /// </summary>
    internal const bool GpuLoadEnabled = false;

    /// <summary>The gate as a read-only value for the other assemblies (the CLI, the MCP server and the GUI). Not a switch.</summary>
    public static bool GpuLoadOpen => GpuLoadEnabled;

    /// <summary>
    /// The kinds a caller may start or ask for by name: every kind, minus gpu while its gate is closed. Saved results of any kind are readable
    /// regardless (DESIGN-D §2).
    /// </summary>
    public static IReadOnlyList<CheckKind> OfferedKinds { get; } = BuildOfferedKinds();

    private static IReadOnlyList<CheckKind> BuildOfferedKinds()
    {
        var kinds = new List<CheckKind> { CheckKind.System, CheckKind.Cpu, CheckKind.Memory, CheckKind.Storage };
        if (GpuLoadOpen)
        {
            kinds.Add(CheckKind.Gpu);
        }

        return kinds;
    }
}

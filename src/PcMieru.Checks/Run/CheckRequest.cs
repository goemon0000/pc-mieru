namespace PcMieru.Checks;

/// <summary>
/// What a caller asks for (DESIGN-A §2). <see cref="Duration"/> is the length of a load test (CPU, memory and GPU): 30, 120 or 300 seconds,
/// or null for the check's own default; the other kinds take none. <see cref="AllowElevation"/> is for the storage check only: it lets the
/// inspection hand the drives Windows denied to the elevated helper, and it is a separate, explicit user action (false is the default).
/// <see cref="GpuAdapter"/> is for the GPU check only: the adapter ID (<c>luid_0x........_0x........</c>) of the card it runs on; null means the only
/// NVIDIA card of the machine, and with two or more the check refuses to start.
/// A request that breaks these rules is a programming error and throws <see cref="ArgumentException"/> before anything starts: no run
/// exists, nothing is saved.
/// </summary>
public sealed record CheckRequest(CheckKind Kind, TimeSpan? Duration = null, bool AllowElevation = false, string? GpuAdapter = null)
{
    /// <summary>The load lengths a request may name.</summary>
    public static IReadOnlyList<TimeSpan> AllowedDurations { get; } = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(300)];

    /// <summary>What is wrong with the request, or null when it is fine.</summary>
    public string? Problem
    {
        get
        {
            if (!Enum.IsDefined(Kind))
            {
                return "The kind of check is not known.";
            }

            if (Duration is { } duration)
            {
                if (Kind is not (CheckKind.Cpu or CheckKind.Memory or CheckKind.Gpu))
                {
                    return "A duration belongs to a CPU, memory or GPU check only.";
                }

                if (!AllowedDurations.Contains(duration))
                {
                    return "The duration must be 30, 120 or 300 seconds.";
                }
            }

            if (GpuAdapter is not null)
            {
                // The card the GPU check runs on, as an adapter ID in the spelling of the GPU list. No other kind has one.
                if (Kind != CheckKind.Gpu)
                {
                    return "GpuAdapter belongs to the GPU check only.";
                }

                if (!PcMieru.Checks.Load.GpuLuid.TryParse(GpuAdapter, out _))
                {
                    return "GpuAdapter is not an adapter ID of the GPU list.";
                }
            }

            if (AllowElevation && Kind != CheckKind.Storage)
            {
                return "AllowElevation belongs to the storage check only.";
            }

            return null;
        }
    }

    /// <summary>Throws <see cref="ArgumentException"/> when <see cref="Problem"/> says something.</summary>
    public void EnsureValid()
    {
        if (Problem is { } problem)
        {
            throw new ArgumentException(problem, nameof(CheckRequest));
        }
    }
}

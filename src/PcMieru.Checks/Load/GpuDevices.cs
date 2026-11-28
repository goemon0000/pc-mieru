namespace PcMieru.Checks;

/// <summary>A card the GPU check may run on, as the window shows it: <see cref="AdapterId"/> is what <see cref="CheckRequest.GpuAdapter"/> carries.</summary>
public sealed record GpuDeviceChoice(string AdapterId, string Name, string? Location = null);

/// <summary>
/// The cards that may be picked. <see cref="Refusal"/> is set when there is none to pick (no NVIDIA card) or the machine could not be matched one to one;
/// it is the fixed evidence code the result of such a run would carry, so the window says it in the words of that code.
/// </summary>
public sealed record GpuDeviceListing(IReadOnlyList<GpuDeviceChoice> Devices, CheckEvidenceCode? Refusal);

/// <summary>Where the window gets its list of cards. Asked on a thread of its own, never on the UI thread; it may take a moment.</summary>
public interface IGpuPickerSource
{
    GpuDeviceListing List();
}

/// <summary>
/// The sources of the window's picker (DESIGN-D 4.1). There is one for the machine and nothing else here: the window asks for it only when the GPU
/// gate is open, so a closed build never reaches this class.
/// </summary>
public static class GpuPickerSources
{
    /// <summary>The cards of this machine, matched like a run matches them. Nothing is opened before <see cref="IGpuPickerSource.List"/>.</summary>
    public static IGpuPickerSource Live() => new TargetBacked(static () => Load.GpuTargetResolver.CreateDefault());

    internal static IGpuPickerSource Over(Load.IGpuTargetSource targets) => new TargetBacked(() => targets);

    private sealed class TargetBacked(Func<Load.IGpuTargetSource> make) : IGpuPickerSource
    {
        public GpuDeviceListing List()
        {
            try
            {
                var listing = make().List();
                if (listing.Refusal is { } refusal)
                {
                    return new GpuDeviceListing([], Load.GpuTargetRefusals.Evidence(refusal));
                }

                if (listing.Candidates.Count == 0)
                {
                    return new GpuDeviceListing([], CheckEvidenceCode.GpuTargetUnavailable);
                }

                // The location is shown only when there is more than one card to tell apart (DESIGN-D 3.1).
                var many = listing.Candidates.Count > 1;
                return new GpuDeviceListing(
                    [.. listing.Candidates.Select(c => new GpuDeviceChoice(c.Luid.Text, c.Name, many ? c.Pci.ToString() : null))],
                    null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new GpuDeviceListing([], CheckEvidenceCode.GpuTargetUnavailable);
            }
        }
    }
}

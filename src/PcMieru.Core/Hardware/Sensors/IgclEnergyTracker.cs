namespace PcMieru.Core.Hardware.Sensors;

/// <summary>
/// Turns the energy counter of IGCL (microjoules, with its own microsecond timestamp) into a power, per GPU, from two readings. The first
/// reading of a GPU has no power yet (<see cref="IgclResult.NeedsTwoSamples"/>); a reset counter, a timestamp that did not advance or a window
/// that is too short or too old never gives a number. Only a window that is merely too short keeps the old reading, so the next one is longer.
/// </summary>
internal sealed class IgclEnergyTracker
{
    private const int MaxGpus = 16;

    private readonly object _gate = new();
    private readonly Dictionary<string, (ulong Energy, ulong Time)> _last = new(StringComparer.Ordinal);

    /// <summary>Records one reading and returns the power since the previous one: a number (watts) or a code that says why there is none.</summary>
    public VendorNumber Update(string gpuId, ulong energyMicrojoules, ulong timestampMicroseconds)
    {
        lock (_gate)
        {
            if (!_last.TryGetValue(gpuId, out var previous))
            {
                if (_last.Count >= MaxGpus)
                {
                    _last.Clear();
                }

                _last[gpuId] = (energyMicrojoules, timestampMicroseconds);
                return VendorNumber.Failed(IgclResult.NeedsTwoSamples);
            }

            var window = IgclUnits.CheckEnergyWindow(previous.Energy, previous.Time, energyMicrojoules, timestampMicroseconds);
            switch (window)
            {
                case IgclEnergyWindow.Usable:
                    _last[gpuId] = (energyMicrojoules, timestampMicroseconds);
                    return VendorNumber.Of((double)(energyMicrojoules - previous.Energy) / (timestampMicroseconds - previous.Time));
                case IgclEnergyWindow.TooClose:
                    return VendorNumber.Failed(IgclResult.NeedsTwoSamples);
                case IgclEnergyWindow.TooOld:
                    _last[gpuId] = (energyMicrojoules, timestampMicroseconds);
                    return VendorNumber.Failed(IgclResult.NeedsTwoSamples);
                default:
                    _last[gpuId] = (energyMicrojoules, timestampMicroseconds);
                    return VendorNumber.Failed(IgclResult.PowerWindowRejected);
            }
        }
    }

    /// <summary>Forgets a GPU's last reading (its handle was lost or the driver was reopened), so a counter that restarted is not read as a window.</summary>
    public void Forget(string gpuId)
    {
        lock (_gate)
        {
            _last.Remove(gpuId);
        }
    }
}

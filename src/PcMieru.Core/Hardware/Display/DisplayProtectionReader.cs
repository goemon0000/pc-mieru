using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Hardware.Display;

internal sealed class DisplayProtectionReader(SensorHostClient? sensors) : IReadOnlyDisplayProtection
{
    public Task<DisplayProtectionReport> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return sensors?.ReadDisplayProtectionAsync(cancellationToken)
            ?? Task.FromResult(DisplayProtection.Empty(ValueStatus.Unsupported, "apiUnavailable"));
    }
}

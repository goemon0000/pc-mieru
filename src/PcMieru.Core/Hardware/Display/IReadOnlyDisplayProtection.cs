namespace PcMieru.Core.Hardware.Display;

/// <summary>One on-demand read of the current display protection evidence.</summary>
public interface IReadOnlyDisplayProtection
{
    Task<DisplayProtectionReport> ReadAsync(CancellationToken cancellationToken);
}

using PcMieru.Wire;

namespace PcMieru.Core.Management;

/// <summary>
/// The real <see cref="IProtectionPolicy"/>: the verdict of <see cref="ProcessGuard.Inspect"/> (query rights only, the
/// same rules the operations apply on their own handle), in the user's language. Only a fully answered "nothing
/// protects it" is <see cref="ProtectionKind.None"/>; a question that failed is <see cref="ProtectionKind.Unknown"/>,
/// which is refused exactly like Protected by everything that calls this. When the question failed because the process
/// has certainly ended, the verdict says so (<see cref="ProtectionVerdict.Ended"/>), so nobody calls it "protected".
/// </summary>
public sealed class ProtectionPolicy : IProtectionPolicy
{
    private readonly Func<ProcessKey, ProtectionAssessment> _inspect;
    private readonly Func<ProcessKey, bool> _isGone;

    public ProtectionPolicy()
    {
        var self = ProcessOperations.CurrentSelf();
        var systemDirectory = Environment.SystemDirectory;
        _inspect = key => ProcessGuard.Inspect(key.Pid, key.CreateTime, self, systemDirectory);
        _isGone = new ToolhelpProcessTable().IsGone;
    }

    /// <summary>For tests: the answers come from <paramref name="inspect"/> and <paramref name="isGone"/> instead of the system.</summary>
    internal ProtectionPolicy(Func<ProcessKey, ProtectionAssessment> inspect, Func<ProcessKey, bool>? isGone = null)
    {
        _inspect = inspect;
        _isGone = isGone ?? (_ => false);
    }

    public ProtectionVerdict Evaluate(ProcessKey key)
    {
        ProtectionAssessment assessment;
        try
        {
            assessment = _inspect(key);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Whatever went wrong, "allowed" is never the answer.
            assessment = new ProtectionAssessment(ProtectionOutcome.Unknown, ProtectionReason.CannotConfirm);
        }

        return assessment.Outcome switch
        {
            ProtectionOutcome.Allowed => new ProtectionVerdict(ProtectionKind.None, null),
            ProtectionOutcome.Protected => new ProtectionVerdict(ProtectionKind.Protected, Strings.Get(ProcessGuard.KeyFor(assessment.Reason))),
            _ when HasEnded(key) => new ProtectionVerdict(ProtectionKind.Unknown, Strings.Get(MessageKeys.ProcessGone)) { Ended = true },
            _ => new ProtectionVerdict(ProtectionKind.Unknown, Strings.Get(MessageKeys.ProtectedUnknown)),
        };
    }

    private bool HasEnded(ProcessKey key)
    {
        try
        {
            return _isGone(key);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }
}

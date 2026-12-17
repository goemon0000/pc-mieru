using Xunit;

namespace PcMieru.Update.Tests;

/// <summary>What a test that reads a publish made by tools/publish.ps1 says when nobody made one.</summary>
internal static class RealPublishEnvironment
{
    /// <summary>Null when the variable names something; otherwise why the test is skipped. Skipped (and shown as skipped, with this reason), never failed: a normal run and CI have no publish.</summary>
    public static string? SkipReason(string variable, Func<string, string?> getVariable) =>
        string.IsNullOrWhiteSpace(getVariable(variable))
            ? $"needs a publish made by tools/publish.ps1: set {variable} (see the head of the test file)"
            : null;
}

/// <summary>A fact that is skipped, with the reason, when the variable that names the publish is not set. xUnit 2 cannot skip from inside a test, so the reason is decided when the test is discovered.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RealPublishFactAttribute : FactAttribute
{
    public RealPublishFactAttribute(string variable) => Skip = RealPublishEnvironment.SkipReason(variable, Environment.GetEnvironmentVariable);
}

/// <summary>The same for a theory: with the variable unset every row is skipped.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RealPublishTheoryAttribute : TheoryAttribute
{
    public RealPublishTheoryAttribute(string variable) => Skip = RealPublishEnvironment.SkipReason(variable, Environment.GetEnvironmentVariable);
}

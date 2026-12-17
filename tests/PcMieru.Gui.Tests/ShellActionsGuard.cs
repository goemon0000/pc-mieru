using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace PcMieru.Gui.Tests;

/// <summary>
/// ShellActions.Start really starts a program (Explorer, the default browser, the program a CSV is opened with). A test that reaches an "open" button
/// without swapping it would start one on the PC that runs the tests (and on a CI runner, hang or fail there). So for the whole test assembly the default is a
/// stub that throws: a test that wants to see what would be started swaps <c>ShellActions.Start</c> itself (and puts the previous one back), as the
/// recording tab and update tests do; one that does not, fails with the name of what it tried to start.
/// </summary>
internal static class ShellActionsGuard
{
    [ModuleInitializer]
#pragma warning disable CA2255 // A test assembly, not a library: this is the one place that sets the process-wide default before any test runs.
    internal static void Install() => ShellActions.Start = Refuse;
#pragma warning restore CA2255

    /// <summary>The guard is what the tests start with (and what the swapping tests put back), so it is noticed if it stops being installed.</summary>
    public sealed class GuardTests
    {
        [Fact]
        public void A_test_that_does_not_swap_ShellActions_Start_cannot_start_a_program()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => ShellActions.OpenFolder(@"C:\never-opened"));
            Assert.Contains("without swapping ShellActions.Start", ex.Message, StringComparison.Ordinal);
        }
    }

    private static void Refuse(ProcessStartInfo info) =>
        throw new InvalidOperationException(
            $"a test started a program through ShellActions without swapping ShellActions.Start: '{info.FileName}' {info.Arguments} (Verb '{info.Verb}')");
}

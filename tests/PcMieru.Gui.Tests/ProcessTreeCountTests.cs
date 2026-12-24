using PcMieru.Wire;

namespace PcMieru.Gui.Tests;

/// <summary>What the message after ending a process tree counts as ended and as not ended.</summary>
public class ProcessTreeCountTests
{
    [Fact]
    public void A_process_that_was_already_gone_is_not_counted_as_one_that_could_not_be_ended()
    {
        OperationDetail[] details =
        [
            new("ping.exe (11)", OperationCode.Ok, string.Empty),
            new("cmd.exe (10)", OperationCode.Gone, string.Empty),
            new("a.exe (12)", OperationCode.Denied, string.Empty),
            new("b.exe (13)", OperationCode.Protected, string.Empty),
            new("c.exe (14)", OperationCode.Error, string.Empty),
        ];

        Assert.Equal((2, 3), ProcessesPage.CountEnded(details));
        Assert.Equal((2, 0), ProcessesPage.CountEnded(details[..2]));
        Assert.Equal((0, 0), ProcessesPage.CountEnded([]));
    }
}

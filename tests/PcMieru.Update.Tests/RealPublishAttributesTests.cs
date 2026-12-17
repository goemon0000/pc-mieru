using Xunit;

namespace PcMieru.Update.Tests;

public sealed class RealPublishAttributesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_unset_variable_gives_a_reason_that_names_it(string? value)
    {
        var reason = RealPublishEnvironment.SkipReason("PCMIERU_TRIAL_FOLDER", _ => value);

        Assert.NotNull(reason);
        Assert.Contains("PCMIERU_TRIAL_FOLDER", reason);
    }

    [Fact]
    public void A_variable_that_names_something_gives_no_reason()
    {
        Assert.Null(RealPublishEnvironment.SkipReason("PCMIERU_TRIAL_FOLDER", _ => @"C:\somewhere"));
    }

    [Fact]
    public void The_variable_asked_for_is_the_variable_read()
    {
        string? asked = null;

        _ = RealPublishEnvironment.SkipReason("PCMIERU_TRIAL_ZIP", name =>
        {
            asked = name;
            return null;
        });

        Assert.Equal("PCMIERU_TRIAL_ZIP", asked);
    }
}

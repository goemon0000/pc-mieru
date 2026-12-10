using PcMieru.Core.Hardware.Sensors;

namespace PcMieru.Core.Tests.Hardware;

/// <summary>ControlLib.dll is loaded from the Windows system directory by its full path and from nowhere else; every other spelling is refused before a load.</summary>
public class IgclPathTests
{
    private const string System32 = @"C:\WINDOWS\system32";

    [Fact]
    public void TheTrustedPathIsTheSystemDirectoryPlusTheLibraryName()
    {
        Assert.Equal(@"C:\WINDOWS\system32\ControlLib.dll", IgclPath.Trusted(System32));
        Assert.Equal(@"C:\WINDOWS\system32\ControlLib.dll", IgclPath.Trusted(System32 + @"\"));
        Assert.True(IgclPath.IsTrusted(IgclPath.Trusted(System32), System32, out var reason));
        Assert.Equal(string.Empty, reason);
    }

    [Theory]
    [InlineData(@"c:\windows\SYSTEM32\controllib.DLL")]
    public void TheCaseOfTheNameDoesNotMatterOnWindows(string path) =>
        Assert.True(IgclPath.IsTrusted(path, System32, out _));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ControlLib.dll")]                                            // a bare name would be searched for
    [InlineData(@".\ControlLib.dll")]                                          // relative
    [InlineData(@"\ControlLib.dll")]                                           // rooted on the current drive
    [InlineData(@"C:\Program Files\PC Mieru\ControlLib.dll")]                  // the app's own folder
    [InlineData(@"C:\Users\someone\Downloads\ControlLib.dll")]                 // a user-writable place
    [InlineData(@"C:\WINDOWS\system32\DriverStore\FileRepository\iigd_dch.inf_amd64_0123456789abcdef\ControlLib.dll")] // driver store: not a second place
    [InlineData(@"C:\WINDOWS\system32\..\system32\ControlLib.dll")]            // dot-dot
    [InlineData(@"C:\WINDOWS\system32\.\ControlLib.dll")]                      // dot segment
    [InlineData(@"C:\WINDOWS\system32/ControlLib.dll")]                        // alternate separator
    [InlineData(@"C:\WINDOWS\system32\\ControlLib.dll")]                       // doubled separator
    [InlineData(@"C:\WINDOWS\system32\ControlLib.dll.")]                       // trailing dot
    [InlineData(@"C:\WINDOWS\system32\ControlLib.dll ")]                       // trailing space
    [InlineData(@"C:\WINDOWS\system32\ControlLib.dll:stream")]                 // alternate data stream
    [InlineData(@"\\server\share\ControlLib.dll")]                             // UNC
    [InlineData(@"\\?\C:\WINDOWS\system32\ControlLib.dll")]                    // device-path prefix
    [InlineData(@"\\.\C:\WINDOWS\system32\ControlLib.dll")]
    [InlineData(@"D:\WINDOWS\system32\ControlLib.dll")]                        // another drive
    [InlineData(@"C:\WINDOWS\system32\ControlLib2.dll")]
    [InlineData(@"C:\WINDOWS\system32\ze_loader.dll")]
    [InlineData(@"C:\WINDOWS\SysWOW64\ControlLib.dll")]                        // the 32-bit folder
    public void EveryOtherPathIsRefused(string? path)
    {
        Assert.False(IgclPath.IsTrusted(path, System32, out var reason));
        Assert.StartsWith("igcl-path-refused", reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"relative\system32")]
    [InlineData(@"\\server\share\system32")]
    [InlineData(@"C:\WINDOWS\..\system32")]
    [InlineData(@"C:\WINDOWS\system32.")]
    [InlineData("C:\\WINDOWS\\sys:tem32")]
    [InlineData(@"C:")]
    public void ASystemDirectoryThatIsNotAPlainLocalPathMakesEverythingRefused(string? systemDirectory)
    {
        var path = systemDirectory is null ? @"C:\WINDOWS\system32\ControlLib.dll" : (systemDirectory.TrimEnd('\\') + @"\ControlLib.dll");
        Assert.False(IgclPath.IsTrusted(path, systemDirectory, out var reason));
        Assert.StartsWith("igcl-path-refused", reason);
    }

    [Fact]
    public void WhenTheLibraryIsThereTheGateGivesTheTrustedPathAndNothingElse()
    {
        string? looked = null;
        var gate = IgclPath.Resolve(System32, p => { looked = p; return true; });
        Assert.True(gate.Allowed);
        Assert.Equal(IgclGateOutcome.Ok, gate.Outcome);
        Assert.Equal(@"C:\WINDOWS\system32\ControlLib.dll", gate.Path);
        Assert.Equal(gate.Path, looked);
    }

    [Fact]
    public void WithoutAnIntelDriverTheLibraryIsAbsentWithAReasonAndNothingIsLoaded()
    {
        var gate = IgclPath.Resolve(System32, _ => false);
        Assert.False(gate.Allowed);
        Assert.Equal(IgclGateOutcome.Absent, gate.Outcome);
        Assert.Equal(string.Empty, gate.Path);
        Assert.Equal("ControlLib.dll was not found (no Intel driver)", gate.Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"..\system32")]
    [InlineData(@"\server\share")]
    public void AnUnexpectedSystemDirectoryIsRefusedWithoutLookingAtTheDisk(string? systemDirectory)
    {
        var looked = false;
        var gate = IgclPath.Resolve(systemDirectory, _ => { looked = true; return true; });
        Assert.Equal(IgclGateOutcome.Refused, gate.Outcome);
        Assert.StartsWith("igcl-path-refused", gate.Reason);
        Assert.Equal(string.Empty, gate.Path);
        Assert.False(looked);
    }

    [Fact]
    public void AThirtyTwoBitProcessIsRefusedBecauseTheLayoutsAreForSixtyFourBit()
    {
        var gate = IgclPath.Resolve(System32, _ => true, is64BitProcess: false);
        Assert.Equal(IgclGateOutcome.Refused, gate.Outcome);
        Assert.StartsWith("igcl-abi-unconfirmed", gate.Reason);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(IOException))]
    public void APermissionOrDiskErrorWhileLookingIsRefusedNotTakenForAbsent(Type error)
    {
        var gate = IgclPath.Resolve(System32, _ => throw (Exception)Activator.CreateInstance(error)!);
        Assert.Equal(IgclGateOutcome.Refused, gate.Outcome);
        Assert.Contains("could not be looked at", gate.Reason);
    }
}

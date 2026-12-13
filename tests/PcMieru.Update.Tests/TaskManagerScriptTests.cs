using System.Text;
using PcMieru.Update.Bundle;

namespace PcMieru.Update.Tests;

public class TaskManagerScriptTests
{
    [Theory]
    [InlineData(BundleFloor.ReplaceTaskManager)]
    [InlineData(BundleFloor.RestoreTaskManager)]
    public void Scripts_are_ascii_with_crlf_and_have_the_shared_safeguards(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "PcMieru.slnx")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found");
        }

        var bytes = File.ReadAllBytes(Path.Combine(root.FullName, "assets", file));
        Assert.All(bytes, b => Assert.True(b <= 127)); // rejects a BOM as well
        var text = Encoding.ASCII.GetString(bytes);
        Assert.EndsWith("\r\n", text);
        Assert.DoesNotMatch(@"(?<!\r)\n|\r(?!\n)", text);

        Assert.Contains("%~f0", text);
        Assert.Contains("-NoProfile -Command", text);
        Assert.Contains("IsInRole", text);
        Assert.Contains("-Verb RunAs", text);
        Assert.Contains("elevation was declined or failed", text);
        Assert.Contains("if ($null -eq $code) { $code = 1 }", text);   // an elevated child with no exit code is a failure, not a success
        Assert.Contains("Image File Execution Options\\taskmgr.exe", text);
        Assert.Contains("'LocalMachine', 'Registry64'", text);
        Assert.Contains("Existing Debugger", text);
        Assert.Contains("if (-not $force)", text);
        Assert.Contains("Use /force", text);
        Assert.Contains("if not defined PCMI_TASKMGR_NOPAUSE pause", text);
        Assert.Contains("exit /b %PCMI_TASKMGR_EXIT%", text);
        Assert.Contains("exit 0", text);
        Assert.Contains("leaves Debugger pointing to the old location", text);

        if (file == BundleFloor.ReplaceTaskManager)
        {
            Assert.Contains("%~dp0PCMieru.exe", text);
            Assert.Contains("[IO.File]::Exists($exe)", text);
            Assert.Contains("""$exe.IndexOfAny([char[]]'%"')""", text);
            Assert.Contains("""$value = '"' + $exe + '"'""", text);
            Assert.Contains("/v Debugger /t REG_SZ /d ", text);
            Assert.Contains("/f /reg:64", text);
            Assert.Contains("$actual.Value -cne $value", text);
            Assert.Contains("Replaced. Press Ctrl+Shift+Esc to try.", text);
        }
        else
        {
            Assert.Contains("already original", text);
            var registryCommand = Assert.Single(text.Split("\r\n"), line => line.Contains("$reg delete", StringComparison.Ordinal));
            Assert.Equal("""    & $reg delete ('HKLM\' + $subkey) /v Debugger /f /reg:64""", registryCommand);
            Assert.Contains("if ($null -ne (Read-Debugger))", text);
            Assert.Contains("Restored.", text);
        }
    }

    [Fact]
    public void Publish_leaves_the_batches_out_of_the_zip_while_the_switch_is_false()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "PcMieru.slnx")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found");
        }

        var publish = File.ReadAllText(Path.Combine(root.FullName, "tools", "publish.ps1"));
        var switches = System.Text.RegularExpressions.Regex.Matches(publish, @"^\$IncludeTaskManagerBatches = \$(true|false)\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.Single(switches);

        // Whatever its value, the copy and the expected-file check both follow the one switch, so the two cannot disagree.
        Assert.Contains("if (-not $IncludeTaskManagerBatches) { break }", publish);
        Assert.Contains("if ($IncludeTaskManagerBatches) { $expected += $taskManagerScripts }", publish);

        // Until 0.7.5 the switch stays false: a 0.7.3 or older updater rejects any .cmd in the zip.
        Assert.Equal("false", switches[0].Groups[1].Value);
    }
}

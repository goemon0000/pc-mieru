using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Microsoft.Win32;
using PcMieru.Checks;
using PcMieru.Checks.Load;
using PcMieru.Core.Hardware.Sensors;
using PcMieru.TestSupport;

namespace PcMieru.GpuTrial.Tests;

/// <summary>
/// The one card the trial runs on and the facts it records about the machine (DESIGN-D 6 step 1). The card is chosen from the product's own
/// <see cref="GpuTargetResolver.List"/> (DXGI and NVML matched on the PCI location, a streaming tool's indirect-display copy of the card set
/// aside), never by counting DXGI adapter names: exactly one listed candidate whose name has "RTX 5070". With none or several the trial is
/// skipped with the reason. Looking at the machine here reads DXGI and NVML only: no device is made.
/// </summary>
internal sealed record TrialTarget(
    GpuLoadTarget Target,
    string Commit,
    string OsBuild,
    string DriverVersion,
    string GpuName,
    string NvmlName,
    string Luid,
    string Pci)
{
    public const string NameFragment = "RTX 5070";

    private static readonly Lazy<(TrialTarget? Target, string Reason)> Cached = new(Resolve);

    public int NvmlIndex => Target.NvmlHandle.Index;

    /// <summary>The target, or a skip (<see cref="TrialSkipException"/>) with the reason there is none.</summary>
    public static TrialTarget Require()
    {
        var (target, reason) = Cached.Value;
        return target ?? throw new TrialSkipException(reason);
    }

    private static (TrialTarget? Target, string Reason) Resolve()
    {
        try
        {
            var resolver = GpuTargetResolver.CreateDefault();
            var listing = resolver.List();
            if (listing.Refusal is { } refusal)
            {
                return (null, $"the GPUs could not be listed one to one ({GpuTargetRefusals.Code(refusal)})");
            }

            var names = string.Join("; ", listing.Candidates.Select(c => c.Name));
            var matches = listing.Candidates.Where(c => c.Name.Contains(NameFragment, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
            {
                return (null, $"this machine has {matches.Count} NVIDIA adapters named \"{NameFragment}\" (needs exactly one). NVIDIA adapters seen: [{names}]");
            }

            var selected = resolver.Select(matches[0].Luid);
            if (selected.Target is not { } target)
            {
                return (null, $"the RTX 5070 could not be matched to NVML ({(selected.Refusal is { } why ? GpuTargetRefusals.Code(why) : "unknown")}: {selected.Detail})");
            }

            var driver = NvmlReader.OpenShared(out _)?.DriverVersion().Text ?? "unknown";
            return (new TrialTarget(target, CommitOfThisBuild(), OsBuildText(), driver, target.Name, target.NvmlName, target.Luid.Text, target.Pci.ToString()), string.Empty);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // The native side (DXGI, the NVIDIA driver's NVML) is not there on this machine: that is "no usable GPU". Anything else (a NullReferenceException,
            // an InvalidCastException ...) is a fault in the code under trial or in the trial and is thrown on, so it is never reported as a skip.
            return (null, $"the GPU libraries are not usable on this machine ({ex.GetType().Name})");
        }
    }

    private static string OsBuildText()
    {
        var ubr = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", null);
        var version = Environment.OSVersion.Version;
        return $"{version.Major}.{version.Minor}.{version.Build}.{(ubr is int revision ? revision.ToString(CultureInfo.InvariantCulture) : "?")}";
    }

    // The commit the tested tree is at: git rev-parse HEAD from the folder this assembly was built under, else the Checks assembly's informational version.
    private static string CommitOfThisBuild()
    {
        try
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, ".git")) && !File.Exists(Path.Combine(folder.FullName, ".git")))
            {
                folder = folder.Parent;
            }

            if (folder is not null)
            {
                var info = new ProcessStartInfo("git", "rev-parse HEAD")
                {
                    WorkingDirectory = folder.FullName,
                };
                var result = BoundedProcess.Run(info, TimeSpan.FromSeconds(10));
                var text = result.Output.Split('\n')[0].Trim(); // the hash is the first line of stdout; a warning on stderr comes after it
                if (result.ExitCode == 0 && text.Length >= 7)
                {
                    return text;
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // git is not installed or not runnable: falls through to the version the assembly carries.
        }

        return typeof(CheckServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    }
}

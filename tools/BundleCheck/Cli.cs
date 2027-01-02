using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;

namespace PcMieru.BundleCheck;

/// <summary>
/// The real bundle validator as a command line (DESIGN-B 11 step 1). tools/publish.ps1 -Verify runs it, so a release that publish makes is judged by the
/// code the client will use, not by a second implementation in PowerShell.
///
///   BundleCheck zip    &lt;zip&gt; &lt;outer manifest&gt; &lt;version&gt; --floor full|this-build [--sha256 &lt;SHA256.txt&gt; [--delta-zip &lt;app.zip&gt; --delta-json &lt;app.json&gt;]]
///   BundleCheck folder &lt;folder&gt; &lt;version&gt; --floor full|this-build [--outer &lt;outer manifest&gt;]
///   BundleCheck --list &lt;zip&gt;
///   BundleCheck delta  &lt;app.zip&gt; &lt;app.json&gt; &lt;outer manifest&gt; &lt;version&gt;
///   BundleCheck base   &lt;zip&gt; &lt;outer manifest&gt; &lt;version&gt; --sha256 &lt;SHA256.txt&gt;
///   BundleCheck compose --base &lt;folder&gt; --delta &lt;app.zip&gt; --descriptor &lt;app.json&gt; --manifest &lt;outer manifest&gt; --sha256 &lt;SHA256.txt&gt; --out &lt;folder&gt;
///   BundleCheck signatures &lt;folder&gt;
///
/// --floor is required and has no default: <c>full</c> asks for BundleFloor.Full (the whole designed floor, what a release needs and what the client
/// always asks), <c>this-build</c> asks for BundleFloor.ForThisBuild (Full without the files of the later steps). A default would be a silent choice
/// between "every release passes without its Swap.exe" and "the trial fails for a reason nobody can see", so the caller says which, and a missing or
/// misspelled value is a mistake of the command line.
/// --sha256 also checks that SHA256.txt has one line each for the zip and the outer manifest, and that both match the real files. A list of four names
/// (the delta's SHA256.txt: the zip, the manifest, the app.zip and the app.json, WP5 design 2.2) is accepted only together with --delta-zip and
/// --delta-json, so that every line it holds is checked against a real file; one, three, five names or a stray name fail.
/// --list prints the names of the central directory, one per line (LF, ordinal order), and judges nothing but that the zip can be read the way the
/// validator reads it: CI compares the lists of the zips of two PowerShells.
/// delta runs the client's descriptor parser and its subset validator (the app.zip against the outer manifest and the descriptor's list) and writes nothing.
/// base is for a PREVIOUS release (the delta's base): everything zip runs, with an EMPTY floor (a deliberate trust decision, WP5 design 2.2: the base is never
/// installed or trusted, it only supplies bytes whose hashes must equal the NEW release's manifest, and the composed tree is judged with the full floor), and
/// its hash list is read for the zip and the manifest line only: 2 lines, or 4 lines with the expected app.* names, whose hashes are not checked (the base's
/// app.* assets are not downloaded). It has no --floor.
/// compose runs the client's own DeltaCompose against a base folder (the plan, the subset extraction, the copy-forward, the check of the composed tree) into --out,
/// which must be absent or empty; the descriptor, the app.zip and the manifest are checked against the 4-line list first. The zip line of that list is not
/// checked (the full zip is not an input here).
/// signatures looks at every program file of a folder with the client's own signature check and prints one line per unsigned file ("unsigned &lt;path&gt;", ordinal order)
/// and "OK: V valid, U unsigned"; a file whose signature the client would refuse, or could not check, is a FAIL. It never prints who signed. Windows only.
/// Prints "OK: N files, M bytes" and exits 0, or "FAIL &lt;Fault&gt;: &lt;detail&gt;" and exits 1. A mistake in the command line exits 2.
/// It is a class (and not top-level statements) so the tests can run it in-process with their own writers.
/// </summary>
public static class Cli
{
    private const string Usage1 = "usage: BundleCheck zip <zip> <outer manifest> <version> --floor full|this-build [--sha256 <SHA256.txt> [--delta-zip <app.zip> --delta-json <app.json>]]";
    private const string Usage2 = "       BundleCheck folder <folder> <version> --floor full|this-build [--outer <outer manifest>]";
    private const string Usage3 = "       BundleCheck --list <zip>";
    private const string Usage4 = "       BundleCheck delta <app.zip> <app.json> <outer manifest> <version>";
    private const string Usage5 = "       BundleCheck base <zip> <outer manifest> <version> --sha256 <SHA256.txt>";
    private const string Usage6 = "       BundleCheck compose --base <folder> --delta <app.zip> --descriptor <app.json> --manifest <outer manifest> --sha256 <SHA256.txt> --out <folder>";
    private const string Usage7 = "       BundleCheck signatures <folder>";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            if (args.Length >= 4 && args[0] == "zip")
            {
                return RunZip(args, output, error);
            }

            if (args.Length >= 3 && args[0] == "folder")
            {
                return RunFolder(args, output, error);
            }

            if (args.Length == 2 && args[0] == "--list")
            {
                return RunList(args[1], output, error);
            }

            if (args.Length == 5 && args[0] == "delta")
            {
                return RunDelta(args, output, error);
            }

            if (args.Length >= 4 && args[0] == "base")
            {
                return RunBase(args, output, error);
            }

            if (args.Length >= 1 && args[0] == "compose")
            {
                return RunCompose(args, output, error);
            }

            if (args.Length == 2 && args[0] == "signatures")
            {
                return RunSignatures(args[1], output, error);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error.WriteLine("FAIL ReadFailed: " + ex.Message);
            return 1;
        }

        error.WriteLine(Usage1);
        error.WriteLine(Usage2);
        error.WriteLine(Usage3);
        error.WriteLine(Usage4);
        error.WriteLine(Usage5);
        error.WriteLine(Usage6);
        error.WriteLine(Usage7);
        return 2;
    }

    private static int RunSignatures(string folder, TextWriter output, TextWriter error)
    {
        if (!OperatingSystem.IsWindows())
        {
            error.WriteLine("FAIL NotWindows: signatures can only be checked on Windows");
            return 1;
        }

        var names = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .Where(SignaturePolicy.IsProgramFile)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0)
        {
            error.WriteLine("FAIL NoPrograms: the folder holds no .exe and no .dll");
            return 1;
        }

        int valid = 0, unsigned = 0, refused = 0;
        foreach (var name in names)
        {
            var info = Authenticode.Inspect(Path.Combine(folder, name));
            if (SignaturePolicy.Check(name, info) is { } reason)
            {
                error.WriteLine("FAIL Signature: " + reason);
                refused++;
            }
            else if (info.Kind == SignatureKind.Unsigned)
            {
                output.WriteLine("unsigned " + name);
                unsigned++;
            }
            else
            {
                valid++;
            }
        }

        if (refused > 0)
        {
            return 1;
        }

        output.WriteLine($"OK: {valid} valid, {unsigned} unsigned");
        return 0;
    }

    private static int RunList(string zipPath, TextWriter output, TextWriter error)
    {
        using var zip = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        if (!BundleZip.TryListNames(zip, Limits.Default, out var names, out var fault, out var detail))
        {
            return Fail(error, fault, detail);
        }

        // Ordinal order so that the list does not depend on the order the entries were written in, and LF so that it is the same on every platform.
        var sorted = names.ToArray();
        Array.Sort(sorted, StringComparer.Ordinal);
        foreach (var name in sorted)
        {
            output.Write(name);
            output.Write('\n');
        }

        return 0;
    }

    private static int RunZip(string[] args, TextWriter output, TextWriter error)
    {
        string zipPath = args[1], manifestPath = args[2], version = args[3];
        if (!TryOptions(args[4..], allowOuter: false, error, out var floor, out _, out var sha256Path, out var deltaZip, out var deltaJson))
        {
            return 2;
        }

        // The delta's two files go together, and only mean something with a list to check them against.
        if ((deltaZip is null) != (deltaJson is null))
        {
            error.WriteLine("--delta-zip and --delta-json go together");
            return 2;
        }

        if (deltaZip is not null && sha256Path is null)
        {
            error.WriteLine("--delta-zip and --delta-json need --sha256");
            return 2;
        }

        var limits = Limits.Default;
        using var manifestStream = File.OpenRead(manifestPath);
        if (!BundleManifest.TryRead(manifestStream, limits.ManifestBytes, out var outer, out var verdict))
        {
            return Fail(error, verdict.Fault, $"{Path.GetFileName(manifestPath)}: {verdict.Detail}");
        }

        if (sha256Path is not null)
        {
            var wanted = new List<(string Name, string Path)>
            {
                (BundleFormat.ZipName(version), zipPath),
                (BundleFormat.OuterManifestName(version), manifestPath),
            };
            if (deltaZip is not null && deltaJson is not null)
            {
                wanted.Add((BundleFormat.DeltaZipName(version), deltaZip));
                wanted.Add((BundleFormat.DeltaDescriptorName(version), deltaJson));
            }

            var listFault = CheckHashList(sha256Path, wanted, exactNames: true);
            if (listFault is not null)
            {
                return Fail(error, listFault.Value.Fault, listFault.Value.Detail);
            }
        }

        using var zip = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Report(output, error, BundleZip.Validate(zip, version, outer, limits, floor));
    }

    private static int RunFolder(string[] args, TextWriter output, TextWriter error)
    {
        string folder = args[1], version = args[2];
        if (!TryOptions(args[3..], allowOuter: true, error, out var floor, out var outerPath, out _, out _, out _))
        {
            return 2;
        }

        var limits = Limits.Default;
        BundleManifest? outer = null;
        if (outerPath is not null)
        {
            using var manifestStream = File.OpenRead(outerPath);
            if (!BundleManifest.TryRead(manifestStream, limits.ManifestBytes, out outer, out var verdict))
            {
                return Fail(error, verdict.Fault, $"{Path.GetFileName(outerPath)}: {verdict.Detail}");
            }
        }

        return Report(output, error, BundleFolder.Validate(folder, version, outer, limits, floor));
    }

    // BundleCheck base <zip> <outer manifest> <version> --sha256 <SHA256.txt>: a previous release, the empty floor (see the class comment), the zip and manifest lines only.
    private static int RunBase(string[] args, TextWriter output, TextWriter error)
    {
        string zipPath = args[1], manifestPath = args[2], version = args[3];
        string? sha256Path = null;
        var options = args[4..];
        for (var i = 0; i < options.Length; i++)
        {
            var name = options[i];
            if (i + 1 >= options.Length)
            {
                error.WriteLine($"the option {name} needs a value");
                return 2;
            }

            var value = options[++i];
            if (name == "--sha256" && sha256Path is null)
            {
                sha256Path = value;
            }
            else
            {
                // --floor is deliberately not accepted: the empty floor is part of what this command is.
                error.WriteLine($"unknown option {name} {value}");
                return 2;
            }
        }

        if (sha256Path is null)
        {
            error.WriteLine("--sha256 <SHA256.txt> is required");
            return 2;
        }

        var limits = Limits.Default;
        using var manifestStream = File.OpenRead(manifestPath);
        if (!BundleManifest.TryRead(manifestStream, limits.ManifestBytes, out var outer, out var verdict))
        {
            return Fail(error, verdict.Fault, $"{Path.GetFileName(manifestPath)}: {verdict.Detail}");
        }

        var wanted = new List<(string Name, string Path)>
        {
            (BundleFormat.ZipName(version), zipPath),
            (BundleFormat.OuterManifestName(version), manifestPath),
        };
        var listFault = CheckHashList(sha256Path, wanted, exactNames: false, tolerated: [BundleFormat.DeltaZipName(version), BundleFormat.DeltaDescriptorName(version)]);
        if (listFault is not null)
        {
            return Fail(error, listFault.Value.Fault, listFault.Value.Detail);
        }

        using var zip = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Report(output, error, BundleZip.Validate(zip, version, outer, limits, floor: []));
    }

    // BundleCheck delta <app.zip> <app.json> <outer manifest> <version>: the client's descriptor parser and subset validator.
    private static int RunDelta(string[] args, TextWriter output, TextWriter error)
    {
        string appZip = args[1], appJson = args[2], manifestPath = args[3], version = args[4];
        var limits = Limits.Default;
        using var manifestStream = File.OpenRead(manifestPath);
        if (!BundleManifest.TryRead(manifestStream, limits.ManifestBytes, out var outer, out var verdict))
        {
            return Fail(error, verdict.Fault, $"{Path.GetFileName(manifestPath)}: {verdict.Detail}");
        }

        if (!TryDescriptor(appJson, manifestPath, outer, limits, out var descriptor, out var refusal))
        {
            return Fail(error, refusal.Fault, $"{Path.GetFileName(appJson)}: {refusal.Detail}");
        }

        using var zip = new FileStream(appZip, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Report(output, error, BundleZip.ExtractSubset(zip, version, outer, descriptor.Files, limits, _ => Stream.Null));
    }

    // BundleCheck compose --base ... --delta ... --descriptor ... --manifest ... --sha256 ... --out ...: DeltaCompose, the code the client will use, run against a base folder.
    private static int RunCompose(string[] args, TextWriter output, TextWriter error)
    {
        var given = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] known = ["--base", "--delta", "--descriptor", "--manifest", "--sha256", "--out"];
        for (var i = 1; i < args.Length; i++)
        {
            var name = args[i];
            if (i + 1 >= args.Length)
            {
                error.WriteLine($"the option {name} needs a value");
                return 2;
            }

            var value = args[++i];
            if (!known.Contains(name) || !given.TryAdd(name, value))
            {
                error.WriteLine($"unknown or repeated option {name} {value}");
                return 2;
            }
        }

        foreach (var name in known)
        {
            if (!given.ContainsKey(name))
            {
                error.WriteLine($"{name} is required");
                return 2;
            }
        }

        string baseFolder = given["--base"], deltaZip = given["--delta"], descriptorPath = given["--descriptor"], manifestPath = given["--manifest"], listPath = given["--sha256"], outFolder = given["--out"];
        var limits = Limits.Default;

        // The bytes are compared with their SHA256.txt lines before any parser reads them (I2). The zip line is not an input here.
        using var manifestStream = File.OpenRead(manifestPath);
        if (!BundleManifest.TryRead(manifestStream, limits.ManifestBytes, out var outer, out var verdict))
        {
            return Fail(error, verdict.Fault, $"{Path.GetFileName(manifestPath)}: {verdict.Detail}");
        }

        var version = outer.Version;
        var listed = CheckHashList(
            listPath,
            [(BundleFormat.OuterManifestName(version), manifestPath), (BundleFormat.DeltaZipName(version), deltaZip), (BundleFormat.DeltaDescriptorName(version), descriptorPath)],
            exactNames: false,
            tolerated: [BundleFormat.ZipName(version)],
            requireTolerated: true);
        if (listed is not null)
        {
            return Fail(error, listed.Value.Fault, listed.Value.Detail);
        }

        if (!TryDescriptor(descriptorPath, manifestPath, outer, limits, out var descriptor, out var refusal))
        {
            return Fail(error, refusal.Fault, $"{Path.GetFileName(descriptorPath)}: {refusal.Detail}");
        }

        if (Directory.Exists(outFolder) ? Directory.EnumerateFileSystemEntries(outFolder).Any() : File.Exists(outFolder))
        {
            error.WriteLine("--out must be absent or an empty folder");
            return 2;
        }

        // The base is the folder as an Expand-Archive leaves it: the client's CurrentRecord falls back to the folder's own PCMieru.bundle.json.
        var innerPath = Path.Combine(baseFolder, BundleFormat.InnerManifestName);
        if (!File.Exists(innerPath))
        {
            return Fail(error, BundleFault.ReadFailed, $"{BundleFormat.InnerManifestName} is not in the base folder");
        }

        var innerBytes = File.ReadAllBytes(innerPath);
        if (!BundleManifest.TryParse(innerBytes, out var inner, out var innerVerdict))
        {
            return Fail(error, innerVerdict.Fault, $"{BundleFormat.InnerManifestName} of the base: {innerVerdict.Detail}");
        }

        if (!descriptor.Bases.Any(b => b.Version == inner.Version && b.BuildId == inner.BuildId))
        {
            return Fail(error, BundleFault.DeltaReleaseMismatch, $"the base folder is {inner.Version} ({inner.BuildId}), which is none of the descriptor's bases");
        }

        var installed = InstalledRecord.FromBundle(inner, innerBytes);
        var ct = CancellationToken.None;
        try
        {
            Directory.CreateDirectory(outFolder);
            var plan = DeltaCompose.Plan(outer, descriptor, installed);
            if (!plan.Verdict.Ok)
            {
                return FailDelta(error, plan.Verdict);
            }

            using (var zip = new FileStream(deltaZip, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                // No watcher here (a build-time check of a file the person just made): a refusal is the zip's (an I/O failure of the file propagates as an exception, below).
                var extracted = DeltaCompose.FromExtraction(BundleZip.ExtractSubset(zip, version, outer, descriptor.Files, limits, DeltaCompose.CreateInto(outFolder, ct)), ioFailureSeen: false);
                if (!extracted.Ok)
                {
                    return FailDelta(error, extracted);
                }
            }

            var copied = DeltaCompose.CopyForward(plan.CopyForward, baseFolder, outFolder, ct);
            if (!copied.Ok)
            {
                return FailDelta(error, copied);
            }

            var composed = DeltaCompose.CheckComposed(outFolder, version, outer);
            if (!composed.Ok)
            {
                return FailDelta(error, composed);
            }
        }
        catch (Exception ex)
        {
            error.WriteLine($"FAIL {DeltaCompose.Classify(ex, ct)}: {ex.Message}");
            return 1;
        }

        output.WriteLine($"OK: {outer.Files.Count} files, {outer.Files.Sum(f => f.Bytes)} bytes");
        return 0;
    }

    // Reads the descriptor (strict parser) and judges it against the outer manifest and the hash of the manifest as published.
    private static bool TryDescriptor(string descriptorPath, string manifestPath, BundleManifest outer, Limits limits, out DeltaDescriptor descriptor, out BundleVerdict refusal)
    {
        refusal = BundleVerdict.Pass;
        using (var stream = File.OpenRead(descriptorPath))
        {
            if (!DeltaDescriptor.TryRead(stream, limits, out var read, out refusal))
            {
                descriptor = null!;
                return false;
            }

            descriptor = read;
        }

        refusal = descriptor.Validate(outer, Sha256List.HashFile(manifestPath));
        return refusal.Ok;
    }

    private static bool TryOptions(string[] options, bool allowOuter, TextWriter error, out IReadOnlyCollection<string> floor, out string? outerPath, out string? sha256Path, out string? deltaZip, out string? deltaJson)
    {
        floor = BundleFloor.Full; // never used: a missing --floor returns false below
        outerPath = null;
        sha256Path = null;
        deltaZip = null;
        deltaJson = null;
        var floorGiven = false;
        for (var i = 0; i < options.Length; i++)
        {
            var name = options[i];
            if (i + 1 >= options.Length)
            {
                error.WriteLine($"the option {name} needs a value");
                return false;
            }

            var value = options[++i];
            switch (name)
            {
                case "--floor" when value == "this-build":
                    floor = BundleFloor.ForThisBuild;
                    floorGiven = true;
                    break;
                case "--floor" when value == "full":
                    floor = BundleFloor.Full;
                    floorGiven = true;
                    break;
                case "--floor":
                    error.WriteLine($"--floor must be 'full' or 'this-build', not '{value}'");
                    return false;
                case "--outer" when allowOuter:
                    outerPath = value;
                    break;
                case "--sha256" when !allowOuter:
                    sha256Path = value;
                    break;
                case "--delta-zip" when !allowOuter:
                    deltaZip = value;
                    break;
                case "--delta-json" when !allowOuter:
                    deltaJson = value;
                    break;
                default:
                    error.WriteLine($"unknown option {name} {value}");
                    return false;
            }
        }

        if (!floorGiven)
        {
            error.WriteLine("--floor full|this-build is required (there is no default)");
            return false;
        }

        return true;
    }

    // SHA256.txt must say, once each, the hash of every file in wanted, and the hashes must be the real ones.
    //   exactNames: the list holds exactly the wanted names (2, or 4 with the delta's two files): anything else is a fault.
    //   tolerated: names that may also be in the list (their hashes are not checked: the file is not an input of this command); requireTolerated: they must be there.
    // A list that is none of the allowed shapes fails with the same words as before for the 2-name case.
    private static (BundleFault Fault, string Detail)? CheckHashList(string listPath, IReadOnlyList<(string Name, string Path)> wanted, bool exactNames, IReadOnlyList<string>? tolerated = null, bool requireTolerated = false)
    {
        var info = new FileInfo(listPath);
        if (info.Length > Sha256List.MaxBytes)
        {
            return (BundleFault.ReadFailed, $"{BundleFormat.HashListName} is longer than {Sha256List.MaxBytes} bytes");
        }

        var list = Sha256List.Parse(File.ReadAllText(listPath));
        foreach (var (name, path) in wanted)
        {
            var listed = list.For(name);
            if (listed is null)
            {
                return (BundleFault.HashMismatch, $"{BundleFormat.HashListName} has no single line for '{name}'");
            }

            if (!Sha256List.Same(listed, Sha256List.HashFile(path)))
            {
                return (BundleFault.HashMismatch, $"{BundleFormat.HashListName}: the hash of '{name}' is not the real one");
            }
        }

        tolerated ??= [];
        if (requireTolerated)
        {
            foreach (var name in tolerated)
            {
                if (list.For(name) is null)
                {
                    return (BundleFault.HashMismatch, $"{BundleFormat.HashListName} has no single line for '{name}'");
                }
            }
        }

        var allowed = new HashSet<string>(wanted.Select(w => w.Name), StringComparer.Ordinal);
        if (!exactNames)
        {
            foreach (var name in tolerated)
            {
                allowed.Add(name);
            }

            // base: a list of the zip and manifest, or of those and the delta's two names. Anything else (a stray name, a third line of another kind) is refused.
            foreach (var name in list.Names)
            {
                if (!allowed.Contains(name))
                {
                    return (BundleFault.HashMismatch, $"{BundleFormat.HashListName} has a name that is not expected: '{BundleNames.Show(name)}'");
                }
            }

            // 2 or 4 names, never 3 (a half of the delta's pair).
            return list.Names.Count == wanted.Count || list.Names.Count == allowed.Count
                ? null
                : (BundleFault.HashMismatch, $"{BundleFormat.HashListName} has {list.Names.Count} names, not {wanted.Count} or {allowed.Count}");
        }

        if (list.Names.Count != wanted.Count)
        {
            var hint = list.Names.Count == 4 && wanted.Count == 2 ? " (a list of four names needs --delta-zip and --delta-json)" : string.Empty;
            return (BundleFault.HashMismatch, $"{BundleFormat.HashListName} has {list.Names.Count} names, not {wanted.Count}{hint}");
        }

        return null;
    }

    private static int Report(TextWriter output, TextWriter error, BundleResult result)
    {
        if (result.Ok)
        {
            output.WriteLine($"OK: {result.FileCount} files, {result.TotalBytes} bytes");
            return 0;
        }

        return Fail(error, result.Fault, result.Detail);
    }

    private static int Fail(TextWriter error, BundleFault fault, string detail)
    {
        error.WriteLine($"FAIL {fault}: {detail}");
        return 1;
    }

    // The compose steps speak in the client's own words (DeltaReason: Broken, NotApplicable, Transient, Internal), which is what the CI controls look for.
    private static int FailDelta(TextWriter error, DeltaStep step)
    {
        error.WriteLine($"FAIL {step.Reason}: {step.Detail}");
        return 1;
    }
}

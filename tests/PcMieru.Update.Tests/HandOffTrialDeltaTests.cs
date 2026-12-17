using System.IO.Compression;
using System.Text;
using PcMieru.Update.Bundle;
using PcMieru.Update.Feed;
using PcMieru.Update.Staging;
using PcMieru.Update.Transaction;
using Xunit.Sdk;
using Findings = PcMieru.Update.Tests.HandOffTrialTests.Findings;
using Run = PcMieru.Update.Tests.HandOffTrialTests.Run;
using Trial = PcMieru.Update.Tests.HandOffTrialTests.Trial;

namespace PcMieru.Update.Tests;

// The REAL TRIAL of the delta update (pcm-delta/1) on this machine, beside the hand-off trial it stands on (HandOffTrialTests, HandOffTrialKit): the same two real publishes made by tools/publish.ps1 (A, the old
// version, and B, a newer one) and, for B, the delta folder the publish made against A (-DeltaBase <A's outer manifest> -DeltaMode attach -Verify: B's app.zip, app.json and the four-line SHA256.txt). The fake GitHub
// answers from memory (no network) with what the release of B carries: the full zip, the outer manifest, the delta zip, app.json and that SHA256.txt.
//
//   1. Delta, then the real hand-off. The product's own UpdateService with the delta switched on (DeltaEnabled; the product ships it off, the trial does not change that) stages B into the scratch L from the delta and the
//      files of the scratch install; the stage is the tree of B's full zip (same relative paths, same SHA-256 of every file). Then everything the hand-off trial does: the GUI double hands the stage over, the runner swaps
//      it in, the new version starts through the smoke run, and the install is B's generation.
//   2. A broken delta falls back. One byte of the delta zip the fake GitHub serves is flipped (its API digest and SHA256.txt still name the good bytes). The stage still succeeds, from the full zip; state.json says
//      full / Broken and remembers the tag and the hash of the delta; the tree is B's; and a SECOND stage in the same scratch (the first one discarded) does not ask for the delta zip again.
//   3. A state that cannot be written, end to end. The delta stage is whole in memory and in the stage folder, then the final write of state.json fails (state.json.tmp is held open by the trial, the way
//      StateWriteOrderTests does it): the stage is refused as StateUnavailable and no stage folder is left in L.
//
// The delta must APPLY to the A this trial installs: the trial's A has the TEST BUILD of PCMieru.Swap.exe (see TrialInstall), so a delta that does not carry PCMieru.Swap.exe (A's and B's are the same bytes) is not applicable
// to it, and the product would, rightly, fall back to the full zip. That is checked first, with the product's own plan (DeltaCompose.Plan) against the record of the scratch install, and says so in one message.
//
// Every difference of a run is collected into one message together with what is on the disk, as in the hand-off trial. Each fact has its own scratch root (PCM_TEST_TMP) and its own clean-up: what is left under the
// root is killed at the end and the root is deleted.
//
// How to run it: make the two publishes (B with -DeltaBase <A's outer manifest> -DeltaMode attach -Verify), set PCMIERU_TRIAL_A, PCMIERU_TRIAL_B and PCM_TEST_TMP (a folder on a drive letter), and PCMIERU_TRIAL_B_DELTA when
// B's delta folder is not the "delta" folder of B's output, and run `dotnet test tests/PcMieru.Update.Tests -c Debug --filter "FullyQualifiedName~HandOffTrialDeltaTests&FullyQualifiedName!~OwnerLocalHandOffTrialTests"`.
// Without them the facts are SKIPPED, and every normal run (`Category!=RealMachine`) and CI never run them.

/// <summary>The environment variables of the delta trial, and what it says when they are not there.</summary>
internal static class DeltaTrialEnvironment
{
    /// <summary>B's delta folder (what tools/publish.ps1 made as <c>delta\</c>). Without it: the "delta" folder of B's publish output.</summary>
    public const string DeltaFolder = "PCMIERU_TRIAL_B_DELTA";

    /// <summary>The "delta" folder beside the inner folder of a publish, from what PCMIERU_TRIAL_B holds (the output folder, or the inner folder in it).</summary>
    public static string DefaultFolder(string publishB)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(publishB));
        return File.Exists(Path.Combine(folder, BundleFormat.InnerManifestName))
            ? Path.Combine(Path.GetDirectoryName(folder)!, "delta")
            : Path.Combine(folder, "delta");
    }

    /// <summary>
    /// Null when both publishes are named and B's delta folder is there; otherwise why the trial is skipped. The delta folder is the one in <see cref="DeltaFolder"/> or, without it, the default one beside B.
    /// <paramref name="folderExists"/> is how the folder is looked for (the tests of this method pass their own).
    /// </summary>
    public static string? SkipReason(Func<string, string?> getVariable, Func<string, bool>? folderExists = null)
    {
        var missing = new[] { TrialEnvironment.PublishA, TrialEnvironment.PublishB }.Where(name => string.IsNullOrWhiteSpace(getVariable(name))).ToList();
        if (missing.Count > 0)
        {
            return $"the delta hand-off trial needs a publish of A and of B made by tools/publish.ps1 (B with its delta folder): set {string.Join(" and ", missing)} (the -Output folder, or the PCMieru-X.Y.Z-win-x64 folder in it)";
        }

        var given = getVariable(DeltaFolder);
        var folder = string.IsNullOrWhiteSpace(given) ? DefaultFolder(getVariable(TrialEnvironment.PublishB)!) : given;
        return (folderExists ?? Directory.Exists)(folder)
            ? null
            : $"the delta hand-off trial needs the delta folder of B (made by tools/publish.ps1 -DeltaBase <A's outer manifest> -DeltaMode attach -Verify): '{folder}' is not a folder; set {DeltaFolder} to name it";
    }
}

/// <summary>A fact that is skipped (shown as skipped, not failed) when the environment does not name the publishes and the delta folder of B the delta trial needs. The reason is decided when the test is discovered.</summary>
public sealed class HandOffTrialDeltaFactAttribute : FactAttribute
{
    public HandOffTrialDeltaFactAttribute() => Skip = DeltaTrialEnvironment.SkipReason(Environment.GetEnvironmentVariable);
}

/// <summary>
/// B's delta folder as tools/publish.ps1 makes it: the delta zip (<c>PCMieru-X.Y.Z-win-x64.app.zip</c>), its descriptor (<c>.app.json</c>) and SHA256.txt with four lines (B's zip, B's outer manifest, the delta zip, the
/// descriptor). It is read as it is and judged against B's publish before anything is staged: a delta folder that is not B's would end in a fall-back to the full zip that looks like a product fault.
/// </summary>
internal sealed record TrialDeltaPublish(string Folder, string ZipPath, string DescriptorPath, string HashListPath, DeltaDescriptor Descriptor, BundleManifest Outer)
{
    /// <summary>The folder from what the variable holds (or B's default one), read and judged against B. Nothing is written.</summary>
    public static bool TryResolve(string? given, TrialPublish b, out TrialDeltaPublish? delta, out string problem)
    {
        delta = null;
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrWhiteSpace(given) ? Path.Combine(b.Output, "delta") : given));
        if (!Directory.Exists(folder))
        {
            problem = $"'{folder}' is not a folder";
            return false;
        }

        var zip = Path.Combine(folder, BundleFormat.DeltaZipName(b.Version));
        var json = Path.Combine(folder, BundleFormat.DeltaDescriptorName(b.Version));
        var list = Path.Combine(folder, BundleFormat.HashListName);
        if (new[] { zip, json, list }.FirstOrDefault(path => !File.Exists(path)) is { } missing)
        {
            problem = $"'{missing}' is missing: the delta folder must be the whole delta of B's publish (the delta zip, its descriptor and SHA256.txt), made for version {b.Version}";
            return false;
        }

        if (!DeltaDescriptor.TryParse(File.ReadAllBytes(json), Limits.Default, out var descriptor, out var parsed))
        {
            problem = $"the descriptor '{json}' does not parse: {parsed}";
            return false;
        }

        var outerBytes = File.ReadAllBytes(b.OuterManifestPath);
        if (!BundleManifest.TryParse(outerBytes, out var outer, out var outerVerdict))
        {
            problem = $"the outer manifest of B does not parse: {outerVerdict}";
            return false;
        }

        var verdict = descriptor.Validate(outer, Rig.Sha(outerBytes));
        if (!verdict.Ok)
        {
            problem = $"the descriptor '{json}' is not the one of B ({b.Version}, build {b.BuildId}): {verdict}";
            return false;
        }

        var expected = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [BundleFormat.ZipName(b.Version)] = Rig.Sha(File.ReadAllBytes(b.ZipPath)),
            [BundleFormat.OuterManifestName(b.Version)] = Rig.Sha(outerBytes),
            [BundleFormat.DeltaZipName(b.Version)] = Rig.Sha(File.ReadAllBytes(zip)),
            [BundleFormat.DeltaDescriptorName(b.Version)] = Rig.Sha(File.ReadAllBytes(json)),
        };
        var lines = HashListProblems(File.ReadAllText(list), expected);
        if (lines.Count > 0)
        {
            problem = $"'{list}' is not the four-line hash list of B and its delta: {string.Join("; ", lines)}";
            return false;
        }

        delta = new TrialDeltaPublish(folder, zip, json, list, descriptor, outer);
        problem = string.Empty;
        return true;
    }

    /// <summary>
    /// What is wrong with a hash list ("&lt;hash&gt;  &lt;name&gt;" per line) against the hash of each file it must name: a name that is not there, a name twice, a line that is not a pair, a hash that is not the file's.
    /// Empty when the list is exactly the files and their hashes.
    /// </summary>
    public static IReadOnlyList<string> HashListProblems(string text, IReadOnlyDictionary<string, string> expected)
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split("  ", 2, StringSplitOptions.None);
            if (parts.Length != 2)
            {
                problems.Add($"'{line}' is not '<hash>  <name>'");
                continue;
            }

            if (!expected.TryGetValue(parts[1], out var hash))
            {
                problems.Add($"'{parts[1]}' is a name the list must not have");
            }
            else if (!seen.Add(parts[1]))
            {
                problems.Add($"'{parts[1]}' is there twice");
            }
            else if (!string.Equals(parts[0], hash, StringComparison.Ordinal))
            {
                problems.Add($"the hash of '{parts[1]}' is not the file's");
            }
        }

        problems.AddRange(expected.Keys.Where(name => !seen.Contains(name) && !problems.Any(p => p.Contains($"'{name}'", StringComparison.Ordinal))).Select(name => $"'{name}' has no line"));
        return problems;
    }

    /// <summary>
    /// Null when the delta applies to the install whose record is <paramref name="installed"/>: every file of B that the delta does not carry is in the record with B's length and hash (the product's own plan, step 1 of the
    /// delta stage). Otherwise what the plan said and what that usually means in this trial.
    /// </summary>
    public string? PlanProblem(InstalledRecord? installed)
    {
        var plan = DeltaCompose.Plan(Outer, Descriptor, installed);
        return plan.Verdict.Ok
            ? null
            : $"the delta of B does not apply to the A the trial installs ({plan.Verdict.Reason}: {plan.Verdict.Detail}). The trial's A has the TEST BUILD of PCMieru.Swap.exe, so the delta must carry PCMieru.Swap.exe: "
                + "B's publish must have a PCMieru.Swap.exe that differs from A's (made with another -Version), and the delta must be made against A's outer manifest (-DeltaBase)";
    }
}

/// <summary>B's release as the fake GitHub serves it with the delta: B's full zip and outer manifest, the four-line SHA256.txt of the delta folder, and the delta zip and its descriptor (API digests from the good bytes).</summary>
internal sealed record TrialDeltaRelease(FakeRelease Release, TrialGeneration Generation, byte[] DeltaZip, byte[] Descriptor)
{
    public string DeltaZipUrl => Release.AssetUrl(DeltaZipName);

    public string DescriptorUrl => Release.AssetUrl(DescriptorName);

    public string FullZipUrl => Release.AssetUrl(Release.ZipName);

    private string DeltaZipName => BundleFormat.DeltaZipName(Release.Version);

    private string DescriptorName => BundleFormat.DeltaDescriptorName(Release.Version);

    public static TrialDeltaRelease Of(TrialPublish b, TrialDeltaPublish delta)
    {
        var (release, generation) = TrialRelease.Real(b);
        var zip = File.ReadAllBytes(delta.ZipPath);
        var json = File.ReadAllBytes(delta.DescriptorPath);
        var made = new TrialDeltaRelease(release, generation, zip, json);
        release.ShaText = File.ReadAllText(delta.HashListPath);
        release.EditAssets = assets =>
        {
            assets.Add(new FakeAsset(made.DeltaZipName, zip.Length, "uploaded", made.DeltaZipUrl, "sha256:" + FakeRelease.Hex(zip)));
            assets.Add(new FakeAsset(made.DescriptorName, json.Length, "uploaded", made.DescriptorUrl, "sha256:" + FakeRelease.Hex(json)));
        };
        return made;
    }

    /// <summary>Makes the fake GitHub answer for the two delta assets (the full release is already there, <see cref="TrialStage.Service"/> published it); with <paramref name="flipTheZip"/> one byte of the delta zip is another.</summary>
    public void ServeOn(FakeGitHub github, bool flipTheZip)
    {
        github.Bytes(DeltaZipUrl, flipTheZip ? DeltaTrialChecks.Flipped(DeltaZip) : DeltaZip);
        github.Bytes(DescriptorUrl, Descriptor);
    }

    public static int Requests(FakeGitHub github, string url) => github.Urls.Count(u => u == url);

    /// <summary>The tree B's full zip unpacks to: what every stage of B must be, however it got its files.</summary>
    public SortedDictionary<string, string> ExpectedTree() => DeltaTrialChecks.ZipTree(Release.ZipBytes);
}

internal static class DeltaTrialChecks
{
    /// <summary>The files of a release zip by their path below its root folder, each with its SHA-256 (a directory entry is not a file).</summary>
    public static SortedDictionary<string, string> ZipTree(byte[] zip)
    {
        var tree = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
            {
                continue;
            }

            using var stream = entry.Open();
            using var data = new MemoryStream();
            stream.CopyTo(data);
            var slash = name.IndexOf('/');
            tree[slash < 0 ? name : name[(slash + 1)..]] = Rig.Sha(data.ToArray());
        }

        return tree;
    }

    /// <summary>The same bytes with one byte (the middle one) changed: a delta zip that is not the one the release names.</summary>
    public static byte[] Flipped(byte[] bytes)
    {
        var copy = (byte[])bytes.Clone();
        copy[copy.Length / 2] ^= 0x01;
        return copy;
    }

    /// <summary>Equal, element by element: the findings compare with Equals, which is the reference for two lists of different kinds.</summary>
    public static void SameList(this Findings findings, IReadOnlyList<string> expected, IReadOnlyList<string> actual, string what) =>
        findings.Expect(expected.SequenceEqual(actual), $"{what}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");

    /// <summary>The names in the cache folder of L (one folder per stage): empty when there is none or the folder is not there.</summary>
    public static IReadOnlyList<string> StageFolders(string stateFolder)
    {
        var cache = StageLayout.CacheOf(stateFolder);
        return Directory.Exists(cache)
            ? [.. Directory.EnumerateFileSystemEntries(cache).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)]
            : [];
    }
}

[Collection(FeedCollection.Name)]
[Trait("Category", "RealMachine")]
public sealed class HandOffTrialDeltaTests
{
    [HandOffTrialDeltaFact]
    public async Task A_new_version_staged_from_the_delta_is_the_tree_of_the_full_zip_and_is_then_handed_over_swapped_in_verified_and_started()
    {
        using var quiet = new QuietCrashes();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var trial = new Trial("delta-a-to-b");
        var leftovers = string.Empty;
        try
        {
            var (delta, installed) = Prepare(trial);
            var release = TrialDeltaRelease.Of(trial.B, delta);
            var made = TrialStage.Service(release.Release, installed, trial.Paths, inspector: null, disk: null, delta: true);
            release.ServeOn(made.Github, flipTheZip: false);
            var check = await TrialStage.CheckAsync(made.Service, cts.Token);
            var findings = new Findings();
            findings.Expect(check.Validated?.Delta is not null, "the check found no delta in the release of B (the API's assets and SHA256.txt must name the delta zip and its descriptor)");

            var stage = await made.Service.StageAsync(UpdateMode.Automatic, check, cts.Token);
            Assert.True(stage.Kind == UpdateStageKind.Staged, $"the stage did not happen: {stage}{Environment.NewLine}{findings}{Environment.NewLine}{trial.Diagnostics()}");
            var staged = stage.Staged ?? throw new InvalidOperationException("the stage says it happened but names no folder");
            trial.Paths.AssertAllUnderRoot(staged.Folder);
            ExpectStagedFrom(findings, DeltaSource.Delta, release, made, staged);

            Run run;
            try
            {
                run = trial.HandOff(installed, release.Generation, staged);
            }
            catch (XunitException ex) when (findings.Any)
            {
                throw new XunitException($"{ex.Message}{Environment.NewLine}and before it, the stage:{Environment.NewLine}{findings}");
            }

            findings.Equal<(string, string)?>(("committed", "none"), run.LastResult, "update\\last-result.json (outcome, reason)");
            trial.ExpectStarted(findings, run, version: trial.B.Version, message: "committed", to: trial.B.Version, from: null);
            findings.Expect(run.Blocked.All(tag => tag.BuildId != trial.B.BuildId), "a build that was swapped in and verified is in blocked.json");
            trial.ExpectUntouched(findings, run.Target);
            if (findings.Any)
            {
                Assert.Fail($"A to B by the delta: the stage or the swap was not what it must be:{Environment.NewLine}{findings}{Environment.NewLine}{trial.Diagnostics()}");
            }
        }
        finally
        {
            leftovers = trial.CleanUp();
        }

        Assert.True(leftovers.Length == 0, "the trial could not clean up: " + leftovers);
    }

    [HandOffTrialDeltaFact]
    public async Task A_delta_zip_with_one_byte_changed_falls_back_to_the_full_zip_remembers_the_bad_delta_and_is_not_asked_for_again()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var trial = new Trial("delta-broken");
        var leftovers = string.Empty;
        try
        {
            var (delta, installed) = Prepare(trial);
            var release = TrialDeltaRelease.Of(trial.B, delta);
            var made = TrialStage.Service(release.Release, installed, trial.Paths, inspector: null, disk: null, delta: true);
            release.ServeOn(made.Github, flipTheZip: true);
            var check = await TrialStage.CheckAsync(made.Service, cts.Token);
            var findings = new Findings();
            findings.Expect(check.Validated?.Delta is not null, "the check found no delta in the release of B (the API's assets and SHA256.txt must name the delta zip and its descriptor)");

            var first = await made.Service.StageAsync(UpdateMode.Automatic, check, cts.Token);
            Assert.True(first.Kind == UpdateStageKind.Staged, $"the first stage did not happen: {first}{Environment.NewLine}{findings}{Environment.NewLine}{trial.Diagnostics()}");
            var staged = first.Staged ?? throw new InvalidOperationException("the stage says it happened but names no folder");
            trial.Paths.AssertAllUnderRoot(staged.Folder);
            ExpectStagedFrom(findings, DeltaSource.FullAfterBrokenDelta, release, made, staged);
            var state = new UpdateStateStore(made.StateFolder).Read();
            findings.Equal<string?>(check.Validated?.Tag, state.DeltaBrokenTag, "state.json: the tag of the delta that is remembered as bad (DeltaBrokenTag)");
            findings.Equal<string?>(FakeRelease.Hex(release.DeltaZip), state.DeltaBrokenSha, "state.json: the hash of the delta zip that is remembered as bad (DeltaBrokenSha: the one SHA256.txt names)");
            findings.Equal(1, TrialDeltaRelease.Requests(made.Github, release.DeltaZipUrl), "requests for the delta zip after the first stage");

            // The second stage: the first one is discarded (a stage that is whole would simply be reused), and the same check is staged again. The bad delta is known now: nothing asks for it.
            made.Service.DiscardStage();
            findings.SameList([], DeltaTrialChecks.StageFolders(made.StateFolder), "the stage folders in L after the first stage was discarded");
            var second = await made.Service.StageAsync(UpdateMode.Automatic, check, cts.Token);
            Assert.True(second.Kind == UpdateStageKind.Staged, $"the second stage did not happen: {second}{Environment.NewLine}{findings}{Environment.NewLine}{trial.Diagnostics()}");
            var again = second.Staged ?? throw new InvalidOperationException("the second stage says it happened but names no folder");
            trial.Paths.AssertAllUnderRoot(again.Folder);
            findings.Equal(1, TrialDeltaRelease.Requests(made.Github, release.DeltaZipUrl), "requests for the delta zip after the SECOND stage (the bad delta must not be asked for again)");
            findings.Equal(2, TrialDeltaRelease.Requests(made.Github, release.FullZipUrl), "requests for the full zip after the second stage (one for each stage)");
            var after = new UpdateStateStore(made.StateFolder).Read();
            findings.Equal<string?>(StageDiagnostics.Full, after.LastStageSource, "state.json after the second stage: how it got its files (LastStageSource)");
            findings.Equal<string?>("Broken", after.LastDeltaSkip, "state.json after the second stage: why the delta was skipped (LastDeltaSkip)");
            findings.Equal(string.Empty, Rig.Diff(release.ExpectedTree(), DeltaRig.Tree(again.FilesFolder())), "the files of the second stage against the files of B's full zip (path and SHA-256)");
            findings.SameList([Path.GetFileName(again.Folder)], DeltaTrialChecks.StageFolders(made.StateFolder), "the stage folders in L after the second stage");
            if (findings.Any)
            {
                Assert.Fail($"A broken delta: the fall-back was not what it must be:{Environment.NewLine}{findings}{Environment.NewLine}{trial.Diagnostics()}");
            }
        }
        finally
        {
            leftovers = trial.CleanUp();
        }

        Assert.True(leftovers.Length == 0, "the trial could not clean up: " + leftovers);
    }

    [HandOffTrialDeltaFact]
    public async Task A_delta_stage_whose_state_cannot_be_written_is_refused_as_unavailable_and_leaves_no_stage_folder_in_L()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var trial = new Trial("delta-state");
        var leftovers = string.Empty;
        try
        {
            var (delta, installed) = Prepare(trial);
            var release = TrialDeltaRelease.Of(trial.B, delta);
            var made = TrialStage.Service(release.Release, installed, trial.Paths, inspector: null, disk: null, delta: true);
            release.ServeOn(made.Github, flipTheZip: false);
            var check = await TrialStage.CheckAsync(made.Service, cts.Token);
            var findings = new Findings();
            findings.Expect(check.Validated?.Delta is not null, "the check found no delta in the release of B (the API's assets and SHA256.txt must name the delta zip and its descriptor)");

            // The state has no stage yet, so the one write that follows the stage is the final one: its temporary file is held open, as StateWriteOrderTests does, and it cannot be made.
            Directory.CreateDirectory(made.StateFolder);
            UpdateStageResult result;
            using (File.Create(Path.Combine(made.StateFolder, UpdateStateStore.StateFileName + ".tmp")))
            {
                result = await made.Service.StageAsync(UpdateMode.Automatic, check, cts.Token);
            }

            findings.Equal(UpdateStageKind.Refused, result.Kind, "the result of the stage whose state cannot be written (kind)");
            findings.Equal(UpdateRefusal.StateUnavailable, result.Reason, "the result of the stage whose state cannot be written (reason)");
            findings.Expect(result.Staged is null, "the refused stage still names a stage: " + result.Staged?.Folder);
            findings.Equal(1, TrialDeltaRelease.Requests(made.Github, release.DeltaZipUrl), "requests for the delta zip (1: the stage was made from the delta, in memory and in the stage folder, before the write failed)");
            findings.Equal(0, TrialDeltaRelease.Requests(made.Github, release.FullZipUrl), "requests for the full zip (0: the refusal is not a reason to download it)");
            findings.SameList([], DeltaTrialChecks.StageFolders(made.StateFolder), "the stage folders left in L (the folder of a stage state.json does not name must go)");
            findings.Expect(new UpdateStateStore(made.StateFolder).Read().Staged is null, "state.json names a stage after the refusal");
            if (findings.Any)
            {
                Assert.Fail($"A delta stage whose state cannot be written: it was not what it must be:{Environment.NewLine}{findings}{Environment.NewLine}{trial.Diagnostics()}");
            }
        }
        finally
        {
            leftovers = trial.CleanUp();
        }

        Assert.True(leftovers.Length == 0, "the trial could not clean up: " + leftovers);
    }

    /// <summary>A is installed and the runner it places is accepted, B's delta folder is the one of B, and it applies to the A that is installed (see the head of this file): what no stage can be judged without.</summary>
    private static (TrialDeltaPublish Delta, TrialGeneration Installed) Prepare(Trial trial)
    {
        var installed = trial.InstallAndPrepare();
        Assert.True(trial.B.ReleaseProblem() is null, trial.B.ReleaseProblem());
        var given = Environment.GetEnvironmentVariable(DeltaTrialEnvironment.DeltaFolder);
        Assert.True(TrialDeltaPublish.TryResolve(given, trial.B, out var delta, out var problem), $"{DeltaTrialEnvironment.DeltaFolder}: {problem}");
        var found = delta ?? throw new InvalidOperationException("the delta folder was found but not returned");
        var plan = found.PlanProblem(RunnerHandOff.CurrentRecord(trial.Paths.Tx));
        Assert.True(plan is null, plan);
        return (found, installed);
    }

    private enum DeltaSource
    {
        Delta,
        FullAfterBrokenDelta,
    }

    /// <summary>What state.json, the requests of the fake GitHub and the stage folder say about how a stage got its files, and that its files are the files of B's full zip.</summary>
    private static void ExpectStagedFrom(Findings findings, DeltaSource source, TrialDeltaRelease release, TrialService made, StagedUpdate staged)
    {
        var state = new UpdateStateStore(made.StateFolder).Read();
        var viaDelta = source == DeltaSource.Delta;
        findings.Equal<string?>(viaDelta ? StageDiagnostics.Delta : StageDiagnostics.Full, state.LastStageSource, "state.json: how the stage got its files (LastStageSource)");
        findings.Equal<string?>(viaDelta ? null : "Broken", state.LastDeltaSkip, "state.json: why the delta was not used (LastDeltaSkip)");
        findings.Equal<long?>(viaDelta ? release.DeltaZip.Length : null, state.LastStageDeltaBytes, "state.json: the size of the delta zip of the stage (LastStageDeltaBytes)");
        if (viaDelta)
        {
            findings.Expect(state.DeltaBrokenTag is null && state.DeltaBrokenSha is null, $"a delta that worked is remembered as bad ({state.DeltaBrokenTag}, {state.DeltaBrokenSha})");
            findings.Equal(0, TrialDeltaRelease.Requests(made.Github, release.FullZipUrl), "requests for the full zip (0: a delta stage never asks for it)");
        }
        else
        {
            findings.Equal(1, TrialDeltaRelease.Requests(made.Github, release.FullZipUrl), "requests for the full zip (1: the fall-back)");
        }

        findings.Equal(1, TrialDeltaRelease.Requests(made.Github, release.DeltaZipUrl), "requests for the delta zip");
        findings.Equal(string.Empty, Rig.Diff(release.ExpectedTree(), DeltaRig.Tree(staged.FilesFolder())), "the files of the stage against the files of B's full zip (path and SHA-256)");
        findings.SameList([Path.GetFileName(staged.Folder)], DeltaTrialChecks.StageFolders(made.StateFolder), "the stage folders in L");
    }
}

/// <summary>A delta folder the way tools/publish.ps1 lays it out, but small and synthetic, for the plain tests of the helpers of the delta trial.</summary>
internal static class SyntheticDelta
{
    /// <summary>The names of B's files that differ from A's (or that A does not have), and the inner manifest: what a delta of B against A carries.</summary>
    public static IReadOnlyList<string> Changed(TrialPublish a, TrialPublish b)
    {
        var old = a.ReadFiles();
        var names = b.ReadFiles().Where(f => !old.TryGetValue(f.Key, out var data) || !data.AsSpan().SequenceEqual(f.Value)).Select(f => f.Key).ToList();
        names.Add(BundleFormat.InnerManifestName);
        return [.. names.Order(StringComparer.Ordinal)];
    }

    /// <summary>Makes <c>delta\</c> beside the zip of <paramref name="b"/>, carrying <paramref name="carried"/>, and returns its folder.</summary>
    public static string Make(TrialPublish b, TrialPublish a, IReadOnlyCollection<string> carried)
    {
        var folder = Path.Combine(b.Output, "delta");
        Directory.CreateDirectory(folder);
        var files = b.ReadFiles();
        files[BundleFormat.InnerManifestName] = b.ManifestBytes;
        var root = BundleFormat.RootFolder(b.Version);
        var zip = TestBundle.Write(carried.Order(StringComparer.Ordinal).Select(name => new RawEntry(root + "/" + name, files[name])).ToList());
        var outer = File.ReadAllBytes(b.OuterManifestPath);
        var descriptor = new DeltaDescriptor(b.Version, b.BuildId, Rig.Sha(outer), [new DeltaBase(a.Version, a.BuildId)], carried.Order(StringComparer.Ordinal)).ToUtf8Bytes();
        File.WriteAllBytes(Path.Combine(folder, BundleFormat.DeltaZipName(b.Version)), zip);
        File.WriteAllBytes(Path.Combine(folder, BundleFormat.DeltaDescriptorName(b.Version)), descriptor);
        File.WriteAllText(
            Path.Combine(folder, BundleFormat.HashListName),
            $"{Rig.Sha(File.ReadAllBytes(b.ZipPath))}  {BundleFormat.ZipName(b.Version)}\n{Rig.Sha(outer)}  {BundleFormat.OuterManifestName(b.Version)}\n"
                + $"{Rig.Sha(zip)}  {BundleFormat.DeltaZipName(b.Version)}\n{Rig.Sha(descriptor)}  {BundleFormat.DeltaDescriptorName(b.Version)}\n");
        return folder;
    }
}

// The plain tests of the helpers the delta trial stands on (the trial itself needs publishes made by tools/publish.ps1 and minutes of real processes): the skip, the delta folder of a publish, the judgement of that folder,
// the plan that says the delta applies to the install, the tree of a zip, and the flipped byte. They use small synthetic publishes (SyntheticPublish, SyntheticDelta) in scratch folders and start nothing.
public sealed class HandOffTrialDeltaKitTests : IDisposable
{
    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (var folder in _folders)
        {
            Scratch.Delete(folder);
        }
    }

    private string Folder(string label)
    {
        var folder = Scratch.NewFolder(label);
        _folders.Add(folder);
        return folder;
    }

    private static TrialPublish Resolve(string given)
    {
        Assert.True(TrialPublish.TryResolve(given, out var publish, out var problem), problem);
        return publish ?? throw new InvalidOperationException("the publish was found but not returned");
    }

    /// <summary>A (0.4.0) and B (0.5.0) as two synthetic publishes, and B's delta folder against A made to carry <paramref name="carriedOf"/> (null: what differs).</summary>
    private (TrialPublish A, TrialPublish B, string Delta) Publishes(Func<IReadOnlyList<string>, IReadOnlyCollection<string>>? carriedOf = null)
    {
        var a = Resolve(SyntheticPublish.Make(Folder("delta-a"), "0.4.0", SyntheticPublish.FirstBuildId));
        var b = Resolve(SyntheticPublish.Make(Folder("delta-b"), "0.5.0", SyntheticPublish.SecondBuildId));
        var changed = SyntheticDelta.Changed(a, b);
        return (a, b, SyntheticDelta.Make(b, a, carriedOf is null ? changed : carriedOf(changed)));
    }

    [Fact]
    public void The_delta_trial_is_skipped_until_both_publishes_and_the_delta_folder_are_there_and_says_which_is_missing()
    {
        var neither = DeltaTrialEnvironment.SkipReason(_ => null, _ => true);
        Assert.NotNull(neither);
        Assert.Contains(TrialEnvironment.PublishA, neither);
        Assert.Contains(TrialEnvironment.PublishB, neither);

        var onlyA = DeltaTrialEnvironment.SkipReason(name => name == TrialEnvironment.PublishA ? @"C:\a" : null, _ => true);
        Assert.NotNull(onlyA);
        Assert.Contains(TrialEnvironment.PublishB, onlyA);
        Assert.DoesNotContain(TrialEnvironment.PublishA, onlyA);

        // Both publishes, and the default delta folder (beside the inner folder of B, or in the output folder) is not there: the reason names the folder and the variable that overrides it.
        var checkedFolders = new List<string>();
        var noFolder = DeltaTrialEnvironment.SkipReason(
            name => name switch { TrialEnvironment.PublishA => @"C:\a", TrialEnvironment.PublishB => @"C:\out\b", _ => null },
            folder =>
            {
                checkedFolders.Add(folder);
                return false;
            });
        Assert.NotNull(noFolder);
        Assert.Contains(DeltaTrialEnvironment.DeltaFolder, noFolder);
        Assert.Equal([Path.Combine(@"C:\out\b", "delta")], checkedFolders);
        Assert.Contains(Path.Combine(@"C:\out\b", "delta"), noFolder);

        // A named delta folder is the one that is looked for, and when it is there the trial is not skipped.
        checkedFolders.Clear();
        Assert.Null(DeltaTrialEnvironment.SkipReason(
            name => name switch { TrialEnvironment.PublishA => @"C:\a", TrialEnvironment.PublishB => @"C:\out\b", DeltaTrialEnvironment.DeltaFolder => @"D:\my\delta", _ => null },
            folder =>
            {
                checkedFolders.Add(folder);
                return true;
            }));
        Assert.Equal([@"D:\my\delta"], checkedFolders);
        Assert.NotNull(DeltaTrialEnvironment.SkipReason(_ => "   ", _ => true));
    }

    [Fact]
    public void The_delta_trial_fact_is_skipped_exactly_when_the_environment_of_this_run_lacks_a_publish_or_the_delta_folder()
    {
        var fact = new HandOffTrialDeltaFactAttribute();
        Assert.Equal(DeltaTrialEnvironment.SkipReason(Environment.GetEnvironmentVariable), fact.Skip);
    }

    [Fact]
    public void The_default_delta_folder_is_the_one_beside_the_inner_folder_whether_the_output_or_the_inner_folder_is_named()
    {
        var b = Resolve(SyntheticPublish.Make(Folder("delta-default"), "0.5.0", SyntheticPublish.SecondBuildId));
        var expected = Path.Combine(b.Output, "delta");

        Assert.Equal(expected, DeltaTrialEnvironment.DefaultFolder(b.Output));
        Assert.Equal(expected, DeltaTrialEnvironment.DefaultFolder(b.Output + Path.DirectorySeparatorChar));
        Assert.Equal(expected, DeltaTrialEnvironment.DefaultFolder(b.Folder));
    }

    [Fact]
    public void A_delta_folder_that_is_what_the_publish_makes_resolves_and_applies_to_the_install_of_the_old_version()
    {
        var (a, b, _) = Publishes();

        Assert.True(TrialDeltaPublish.TryResolve(null, b, out var delta, out var problem), problem);
        Assert.NotNull(delta);
        Assert.Equal(SyntheticDelta.Changed(a, b), delta.Descriptor.Files);
        Assert.Null(delta.PlanProblem(InstalledRecord.FromBundle(a.Manifest, a.ManifestBytes)));
        Assert.Equal(delta.Folder, Path.GetFullPath(Path.Combine(b.Output, "delta")));
    }

    [Fact]
    public void A_delta_that_leaves_out_a_file_that_changed_does_not_apply_and_the_message_says_what_that_usually_means()
    {
        // The Swap.exe of the trial: a file that differs between the install and B, and that the delta does not carry.
        var (a, b, _) = Publishes(changed => [.. changed.Where(name => name != TrialBrokenBuild.Victim)]);

        Assert.True(TrialDeltaPublish.TryResolve(null, b, out var delta, out var problem), problem);
        var message = delta!.PlanProblem(InstalledRecord.FromBundle(a.Manifest, a.ManifestBytes));

        Assert.NotNull(message);
        Assert.Contains("NotApplicable", message);
        Assert.Contains(RealRunnerPlacement.SwapName, message);
        Assert.Contains(TrialBrokenBuild.Victim, message);
        Assert.NotNull(delta.PlanProblem(null));
    }

    [Fact]
    public void A_delta_folder_that_is_not_the_one_of_this_publish_is_refused_with_the_reason()
    {
        var (_, b, folder) = Publishes();
        Assert.False(TrialDeltaPublish.TryResolve(Path.Combine(b.Output, "nowhere"), b, out _, out var noFolder));
        Assert.Contains("is not a folder", noFolder);

        var json = Path.Combine(folder, BundleFormat.DeltaDescriptorName(b.Version));
        var good = File.ReadAllBytes(json);
        File.WriteAllText(json, Encoding.UTF8.GetString(good).Replace(b.BuildId, SyntheticPublish.FirstBuildId, StringComparison.Ordinal));
        Assert.False(TrialDeltaPublish.TryResolve(null, b, out _, out var otherBuild));
        Assert.Contains("is not the one of B", otherBuild);
        File.WriteAllBytes(json, good);

        var list = Path.Combine(folder, BundleFormat.HashListName);
        var text = File.ReadAllText(list);
        File.WriteAllText(list, string.Join('\n', text.Split('\n').Take(3)) + "\n");
        Assert.False(TrialDeltaPublish.TryResolve(null, b, out _, out var threeLines));
        Assert.Contains(BundleFormat.DeltaDescriptorName(b.Version), threeLines);
        File.WriteAllText(list, text);

        File.Delete(Path.Combine(folder, BundleFormat.DeltaZipName(b.Version)));
        Assert.False(TrialDeltaPublish.TryResolve(null, b, out _, out var noZip));
        Assert.Contains(BundleFormat.DeltaZipName(b.Version), noZip);
    }

    [Fact]
    public void The_hash_list_check_names_a_line_that_is_missing_twice_unknown_or_not_the_files()
    {
        var expected = new Dictionary<string, string> { ["one.zip"] = "aa", ["two.json"] = "bb" };

        Assert.Empty(TrialDeltaPublish.HashListProblems("aa  one.zip\nbb  two.json\n", expected));
        Assert.Empty(TrialDeltaPublish.HashListProblems("aa  one.zip\r\nbb  two.json\r\n", expected));
        Assert.Contains(TrialDeltaPublish.HashListProblems("aa  one.zip\n", expected), p => p.Contains("two.json", StringComparison.Ordinal) && p.Contains("no line", StringComparison.Ordinal));
        Assert.Contains(TrialDeltaPublish.HashListProblems("aa  one.zip\naa  one.zip\nbb  two.json\n", expected), p => p.Contains("twice", StringComparison.Ordinal));
        Assert.Contains(TrialDeltaPublish.HashListProblems("aa  one.zip\nbb  two.json\ncc  three.txt\n", expected), p => p.Contains("three.txt", StringComparison.Ordinal));
        Assert.Contains(TrialDeltaPublish.HashListProblems("aa  one.zip\nzz  two.json\n", expected), p => p.Contains("two.json", StringComparison.Ordinal) && p.Contains("hash", StringComparison.Ordinal));
        Assert.Contains(TrialDeltaPublish.HashListProblems("aa one.zip\nbb  two.json\n", expected), p => p.Contains("not '<hash>  <name>'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_tree_of_a_zip_is_its_files_below_the_root_folder_each_with_its_hash()
    {
        var b = Resolve(SyntheticPublish.Make(Folder("delta-tree"), "0.5.0", SyntheticPublish.SecondBuildId));
        var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, data) in b.ReadFiles())
        {
            expected[name] = Rig.Sha(data);
        }

        expected[BundleFormat.InnerManifestName] = Rig.Sha(b.ManifestBytes);

        Assert.Equal(expected, DeltaTrialChecks.ZipTree(File.ReadAllBytes(b.ZipPath)));
    }

    [Fact]
    public void A_flipped_zip_differs_from_the_original_in_exactly_one_byte_and_the_original_is_not_changed()
    {
        var original = Encoding.ASCII.GetBytes("a delta zip of some length");
        var copy = (byte[])original.Clone();

        var flipped = DeltaTrialChecks.Flipped(original);

        Assert.Equal(copy, original);
        Assert.Equal(original.Length, flipped.Length);
        Assert.Equal(1, original.Zip(flipped).Count(pair => pair.First != pair.Second));
    }

    [Fact]
    public void The_stage_folders_of_L_are_the_names_in_its_cache_folder_and_none_when_there_is_none()
    {
        var state = Folder("delta-stage-folders");
        Assert.Empty(DeltaTrialChecks.StageFolders(state));

        Directory.CreateDirectory(Path.Combine(StageLayout.CacheOf(state), "0123456789ab"));
        Assert.Equal(["0123456789ab"], DeltaTrialChecks.StageFolders(state));
    }
}

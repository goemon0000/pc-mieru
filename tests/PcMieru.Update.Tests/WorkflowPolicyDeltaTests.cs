using System.Text.RegularExpressions;

namespace PcMieru.Update.Tests;

/// <summary>
/// What the two workflows and publish.ps1 promise about the delta (WP5, pcm-delta/1; design 2.3): the mode, the proof, the timeouts, the two attach steps.
/// They are text, a step that says one thing in a comment and another in the command is what these tests are for, and a delta step can never be taken for one of the original steps (they are told apart by name).
/// </summary>
public partial class WorkflowPolicyTests
{
    private const string TolerantExpression = "${{ steps.mode.outputs.tolerant == 'true' }}";

    private const string TagPrefix = "github.ref_type == 'tag' && ";

    private const string DeltaAttachInner = "(steps.mode.outputs.mode == 'attach' || steps.mode.outputs.mode == 'gate') && steps.deltastatus.outputs.delta == 'yes' && steps.proof.outcome == 'success' && steps.composed.outcome == 'success'";

    // The ids of the delta steps of release.yml besides the mode step: each one has a limit of its own and is tolerant in report and attach.
    private static readonly string[] ReleaseDeltaIds = ["bundlecheck", "bases", "deltastatus", "proof", "composed", "deltaartifact", "stale", "summary"];

    // The steps of ci.yml that belong to the third publish: no tolerance there, every one gates.
    private static readonly string[] CiDeltaIds = ["deltapublish", "deltaasserts", "proof", "composed"];

    private static string StepName(string step) => Regex.Match(step, @"^\s*- name:\s*(?<n>.+?)\s*$", RegexOptions.Multiline).Groups["n"].Value;

    // A key of the step itself (8 spaces: the "      - name:" line puts the keys of a step at column 8).
    private static string StepKey(string step, string key) => Regex.Match(step, @"^        " + Regex.Escape(key) + @":[ \t]*(?<v>.*?)\s*$", RegexOptions.Multiline).Groups["v"].Value;

    private static string StepId(string step) => StepKey(step, "id");

    private static int StepLimit(string step)
    {
        var text = StepKey(step, "timeout-minutes");
        Assert.True(int.TryParse(text, out var minutes), $"the step '{StepName(step)}' has no timeout-minutes of its own");
        return minutes;
    }

    private static string RunBody(string step)
    {
        var lines = Lines(step);
        var at = Array.FindIndex(lines, l => l == "        run: |");
        Assert.True(at >= 0, $"the step '{StepName(step)}' has no run block");
        // Without the comment lines: a word in a comment ("throw", a flag) must never stand for the code that is meant to hold it.
        return string.Join("\n", lines.Skip(at + 1).TakeWhile(l => l.Length == 0 || l.StartsWith("          ", StringComparison.Ordinal)).Where(l => !l.TrimStart().StartsWith('#')));
    }

    private static string StepById(string yaml, string id)
    {
        var found = Steps(yaml).Where(s => StepId(s) == id).ToArray();
        Assert.True(found.Length == 1, $"expected one step with id '{id}', found {found.Length}");
        return found[0];
    }

    private static string StepByName(string yaml, string name)
    {
        var found = Steps(yaml).Where(s => StepName(s) == name).ToArray();
        Assert.True(found.Length == 1, $"expected one step named '{name}', found {found.Length}");
        return found[0];
    }

    private static int IndexOfStep(string yaml, string step) => Steps(yaml).IndexOf(step);

    // The limit of the job whose header is the given line (4-space key, as the hang-timeout rule of the tests reads it).
    private static int JobLimit(string yaml, string jobHeader)
    {
        var text = string.Join("\n", Lines(yaml));
        var at = text.IndexOf("\n" + jobHeader + "\n", StringComparison.Ordinal);
        Assert.True(at >= 0, $"cannot find the job '{jobHeader.Trim()}'");
        var match = Regex.Match(text[at..], @"^    timeout-minutes:\s*(?<n>\d+)", RegexOptions.Multiline);
        Assert.True(match.Success, $"the job '{jobHeader.Trim()}' has no timeout-minutes");
        return int.Parse(match.Groups["n"].Value);
    }

    // The files of a softprops/action-gh-release step: the lines of its "files: |" block.
    private static string[] AttachedFiles(string step)
    {
        var lines = Lines(step);
        var at = Array.FindIndex(lines, l => l == "          files: |");
        Assert.True(at >= 0, $"the step '{StepName(step)}' has no files list");
        return lines.Skip(at + 1).TakeWhile(l => l.StartsWith("            ", StringComparison.Ordinal)).Select(l => l.Trim()).ToArray();
    }

    private static string[] AttachSteps(string yaml) => Steps(yaml).Where(s => CodeOf(s).Contains("uses: softprops/action-gh-release@v2", StringComparison.Ordinal)).ToArray();

    // ------------------------------------------------------------------------------------------------------------------------- release.yml: the mode

    [Fact]
    public void Release_takes_the_delta_mode_through_env_only_and_refuses_any_word_but_the_four()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var mode = StepById(yaml, "mode");
        var code = CodeOf(mode);
        var body = RunBody(mode);

        // The input, the variable and the default come in by env: the script text holds no expression, so a value is data and never code.
        Assert.DoesNotContain("${{", body, StringComparison.Ordinal);
        Assert.Contains("DELTA_VARS: ${{ vars.PCM_DELTA }}", code, StringComparison.Ordinal);
        Assert.Contains("DELTA_INPUT: ${{ inputs.delta }}", code, StringComparison.Ordinal);
        Assert.Contains("DELTA_YAML_DEFAULT: report", code, StringComparison.Ordinal); // the default of slice 1

        // The word "variable" (the default of the dispatch choice, which cannot be empty) is no choice: it reads the variable, like an empty input.
        Assert.Contains("$fromInput -ne '' -and $fromInput -cne 'variable'", body, StringComparison.Ordinal);

        // Input first, then the variable, then the default.
        var fromInput = body.IndexOf("$env:DELTA_INPUT", StringComparison.Ordinal);
        var fromVariable = body.IndexOf("$env:DELTA_VARS", StringComparison.Ordinal);
        var fromDefault = body.IndexOf("$env:DELTA_YAML_DEFAULT", StringComparison.Ordinal);
        Assert.True(fromInput >= 0 && fromInput < fromVariable && fromVariable < fromDefault, "the order must be input, variable, default");

        // Exactly four words, case-sensitive, and a throw for anything else, naming the source.
        Assert.Contains("-cnotin 'off', 'report', 'attach', 'gate'", body, StringComparison.Ordinal);
        Assert.Contains("throw", body, StringComparison.Ordinal);
        Assert.Contains("the $source says", body, StringComparison.Ordinal);

        // Tolerant in report and attach only; the outputs the other steps read.
        Assert.Contains("$mode -ceq 'report' -or $mode -ceq 'attach'", body, StringComparison.Ordinal);
        Assert.Contains("\"mode=$mode\"", body, StringComparison.Ordinal);
        Assert.Contains("\"tolerant=$tolerant\"", body, StringComparison.Ordinal);
        Assert.Contains("GITHUB_STEP_SUMMARY", body, StringComparison.Ordinal);

        // A wrong variable must stop the run: this step is never tolerant, and it is the first delta step (everything below reads it).
        Assert.DoesNotContain("continue-on-error", code, StringComparison.Ordinal);
        var steps = Steps(yaml);
        var at = steps.IndexOf(mode);
        foreach (var id in ReleaseDeltaIds)
        {
            Assert.True(at < steps.IndexOf(StepById(yaml, id)), $"the mode step comes after the step '{id}'");
        }

        Assert.True(at < steps.IndexOf(PublishSteps(yaml).Single()), "the mode step comes after the publish step");
    }

    [Fact]
    public void Release_dispatch_has_a_delta_choice_whose_default_word_variable_makes_a_dispatch_read_the_variable()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var lines = Lines(yaml);
        var at = Array.FindIndex(lines, l => l == "      delta:");
        Assert.True(at >= 0, "the workflow_dispatch input 'delta' is missing");
        var block = lines.Skip(at + 1).TakeWhile(l => l.StartsWith("        ", StringComparison.Ordinal)).Select(l => l.Trim()).ToArray();
        Assert.Contains("type: choice", block);
        Assert.Contains("default: 'variable'", block); // GitHub does not allow an empty choice: the word stands for it, and a dispatch run reads PCM_DELTA unless it is told otherwise
        Assert.Contains("options: ['variable', 'off', 'report', 'attach', 'gate']", block); // 'off' is quoted: unquoted it is a boolean in YAML 1.1
        Assert.DoesNotContain(block, l => l.Contains("''", StringComparison.Ordinal) && l.StartsWith("options", StringComparison.Ordinal));
        Assert.DoesNotContain(block, l => l.StartsWith("required: true", StringComparison.Ordinal));

        // The input that was there stays as it was.
        var version = lines.Skip(Array.FindIndex(lines, l => l == "      version:") + 1).TakeWhile(l => l.StartsWith("        ", StringComparison.Ordinal)).Select(l => l.Trim()).ToArray();
        Assert.Contains("default: '0.0.0'", version);
    }

    [Fact]
    public void Release_has_one_publish_step_that_is_never_tolerant_and_passes_the_mode_and_the_bases()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var publish = PublishSteps(yaml).Single();
        var code = CodeOf(publish);
        Assert.DoesNotContain("continue-on-error", code, StringComparison.Ordinal);
        Assert.Contains("-Verify", code, StringComparison.Ordinal);

        // In off nothing is added to the call (the hashtable stays empty): the script runs as it did.
        Assert.Contains("$env:DELTA_MODE -ne 'off'", code, StringComparison.Ordinal);
        Assert.Contains("$delta['DeltaMode'] = $env:DELTA_MODE", code, StringComparison.Ordinal);
        Assert.Contains("$delta['DeltaBase']", code, StringComparison.Ordinal);
        Assert.Contains("@delta", code, StringComparison.Ordinal);
        Assert.Contains("DELTA_BASES: ${{ steps.bases.outputs.manifests }}", code, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------------- release.yml: attach

    [Fact]
    public void Release_decides_the_attach_by_outcome_never_by_conclusion_and_the_two_conditions_are_exact_complements()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        Assert.DoesNotContain(".conclusion", CodeOf(yaml), StringComparison.Ordinal); // a failed step with continue-on-error has the conclusion success

        var attaches = AttachSteps(yaml);
        Assert.Equal(2, attaches.Length);
        var withDelta = attaches.Single(s => StepName(s) == "Attach to the release (with the delta)");
        var plain = attaches.Single(s => StepName(s) == "Attach to the release");

        var deltaCondition = StepKey(withDelta, "if");
        Assert.Equal(TagPrefix + DeltaAttachInner, deltaCondition);
        Assert.Contains("steps.proof.outcome == 'success'", deltaCondition, StringComparison.Ordinal);
        Assert.Contains("steps.composed.outcome == 'success'", deltaCondition, StringComparison.Ordinal);

        // The plain step fires exactly when the delta one does not (on a tag): the complement, written out.
        Assert.Equal(TagPrefix + "!(" + DeltaAttachInner + ")", StepKey(plain, "if"));
    }

    [Fact]
    public void Release_attaches_app_zip_and_app_json_only_under_the_delta_condition_and_takes_the_four_line_list_there()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var attaches = AttachSteps(yaml);
        var withDelta = attaches.Single(s => StepName(s) == "Attach to the release (with the delta)");
        var plain = attaches.Single(s => StepName(s) == "Attach to the release");
        const string v = "${{ steps.version.outputs.value }}";

        Assert.Equal(
            [$"dist/PCMieru-{v}-win-x64.zip", $"dist/PCMieru-{v}-win-x64.manifest.json", "dist/delta/SHA256.txt", $"dist/delta/PCMieru-{v}-win-x64.app.zip", $"dist/delta/PCMieru-{v}-win-x64.app.json"],
            AttachedFiles(withDelta));
        Assert.Equal([$"dist/PCMieru-{v}-win-x64.zip", $"dist/PCMieru-{v}-win-x64.manifest.json", "dist/SHA256.txt"], AttachedFiles(plain)); // today's three, the two-line list
        foreach (var step in attaches)
        {
            Assert.Contains("fail_on_unmatched_files: true", CodeOf(step), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("app.", CodeOf(plain), StringComparison.Ordinal);
        Assert.DoesNotContain("dist/delta", CodeOf(plain), StringComparison.Ordinal); // its condition names the delta status (the complement of the other step), its files never name the delta folder

        // The main artifact keeps its three globs; the delta goes to an artifact of its own, which may be empty.
        var main = Steps(yaml).Single(s => CodeOf(s).Contains("uses: actions/upload-artifact@v4", StringComparison.Ordinal) && string.IsNullOrEmpty(StepId(s)));
        Assert.Equal(["dist/PCMieru-*.zip", "dist/PCMieru-*.manifest.json", "dist/SHA256.txt"], Lines(main).SkipWhile(l => l != "          path: |").Skip(1).TakeWhile(l => l.StartsWith("            ", StringComparison.Ordinal)).Select(l => l.Trim()).ToArray());
        Assert.Contains("if-no-files-found: error", CodeOf(main), StringComparison.Ordinal);
        var delta = StepById(yaml, "deltaartifact");
        Assert.Contains("name: PCMieru-${{ steps.version.outputs.value }}-delta", CodeOf(delta), StringComparison.Ordinal);
        Assert.Contains("path: dist/delta/**", CodeOf(delta), StringComparison.Ordinal);
        Assert.Contains("if-no-files-found: ignore", CodeOf(delta), StringComparison.Ordinal);
    }

    [Fact]
    public void Release_removes_stale_delta_assets_before_both_attach_steps_and_names_exactly_the_two()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var stale = StepById(yaml, "stale");
        var code = CodeOf(stale);
        Assert.Equal("github.ref_type == 'tag'", StepKey(stale, "if")); // tag runs, every mode
        Assert.Contains("delete-asset", code, StringComparison.Ordinal);
        Assert.Contains("--yes", code, StringComparison.Ordinal);

        // Exactly the two names of the delta, built from the version and not by a pattern.
        var names = Regex.Matches(code, @"PCMieru-\$\(\$env:VERSION\)-win-x64\.[A-Za-z.]+").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["PCMieru-$($env:VERSION)-win-x64.app.json", "PCMieru-$($env:VERSION)-win-x64.app.zip"], names);
        Assert.DoesNotContain("*", RunBody(stale), StringComparison.Ordinal);

        var at = IndexOfStep(yaml, stale);
        foreach (var attach in AttachSteps(yaml))
        {
            Assert.True(at < IndexOfStep(yaml, attach), "the stale assets are removed after an attach step");
        }

        // A failure there is red only in gate (the step is tolerant in every other mode, off included: it runs in off, and off must never turn a tag red; the script itself only rethrows in gate).
        Assert.Equal("${{ steps.mode.outputs.mode != 'gate' }}", StepKey(stale, "continue-on-error"));
        Assert.Contains("$env:DELTA_MODE -eq 'gate'", code, StringComparison.Ordinal);
        Assert.Contains("the mode, stale-asset and summary steps still run", Read(".github", "workflows", "release.yml"), StringComparison.Ordinal); // the header says what off still runs
    }

    // ------------------------------------------------------------------------------------------------------------------------- release.yml: bases, proof, composed start

    [Fact]
    public void Release_reads_the_bases_by_version_number_and_judges_them_with_bundlecheck_base()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var bases = StepById(yaml, "bases");
        var code = CodeOf(bases);

        Assert.Contains("gh release list --limit 200 --exclude-drafts --exclude-pre-releases --json tagName", code, StringComparison.Ordinal); // the default limit is 30
        Assert.Contains("[version]", code, StringComparison.Ordinal);
        Assert.Contains("Where-Object { $_.Version -lt $current }", code, StringComparison.Ordinal);
        Assert.Contains("Sort-Object -Property Version -Descending", code, StringComparison.Ordinal);
        Assert.Contains("Select-Object -First 2", code, StringComparison.Ordinal);
        Assert.DoesNotContain("createdAt", code, StringComparison.Ordinal); // never by date
        Assert.DoesNotContain("publishedAt", code, StringComparison.Ordinal);

        // The base is read by "BundleCheck base" (empty floor, a previous release), never by "zip ... --floor full".
        Assert.Contains("& $check base ", code, StringComparison.Ordinal);
        Assert.DoesNotContain("--floor", code, StringComparison.Ordinal);
        Assert.DoesNotContain("& $check zip", code, StringComparison.Ordinal);
        Assert.Contains("--sha256", code, StringComparison.Ordinal);
        Assert.Contains("digest", code, StringComparison.Ordinal);
        Assert.Contains("Expand-Archive", code, StringComparison.Ordinal);

        // No earlier release at all is not an error (the first release has no delta); a base that cannot be read is a throw.
        Assert.Contains("$earlier.Count -eq 0", code, StringComparison.Ordinal);
        Assert.Contains("throw \"BundleCheck refused the base", code, StringComparison.Ordinal);
        Assert.True(IndexOfStep(yaml, StepById(yaml, "bundlecheck")) < IndexOfStep(yaml, bases), "the bases are read before the validator is built");
    }

    [Theory]
    [InlineData("ci.yml")]
    [InlineData("release.yml")]
    public void The_delta_proof_composes_compares_with_the_full_zip_without_client_code_and_runs_two_negative_controls(string file)
    {
        var yaml = Read(".github", "workflows", file);
        var proof = StepById(yaml, "proof");
        var code = CodeOf(proof);

        Assert.Contains("compose --base", code, StringComparison.Ordinal);
        Assert.Contains("--descriptor", code, StringComparison.Ordinal);
        Assert.Contains("--sha256", code, StringComparison.Ordinal);
        Assert.DoesNotContain("--floor", code, StringComparison.Ordinal);

        // The comparison does not use client code: the full zip is expanded by Expand-Archive and every file is hashed by Get-FileHash, path set and hashes compared ordinal.
        Assert.Contains("Expand-Archive", code, StringComparison.Ordinal);
        Assert.Contains("Get-FileHash", code, StringComparison.Ordinal);
        Assert.Contains("[StringComparer]::Ordinal", code, StringComparison.Ordinal);
        Assert.Contains("-cne", code, StringComparison.Ordinal);
        Assert.Matches(@"-lt 250\b", code); // at least 250 files are compared, and the count is printed
        Assert.Contains("files compared", code, StringComparison.Ordinal);

        // Two negative controls on a copy of the base: a changed byte and a missing file, in a file the delta does not carry. A control that passes is a throw.
        Assert.Contains("-bxor 0xFF", code, StringComparison.Ordinal);
        Assert.DoesNotContain("HashMismatch", code, StringComparison.Ordinal); // the library names a changed byte of a base file NotApplicable (DeltaCompose), never HashMismatch
        Assert.Contains("-notmatch 'FAIL NotApplicable:'", code, StringComparison.Ordinal); // both controls must be refused with exactly this
        Assert.Contains("$flipped.Text.Contains((Split-Path -Leaf $victim[0]))", code, StringComparison.Ordinal); // the detail names the victim file
        Assert.Contains("-notmatch 'its hash differs'", code, StringComparison.Ordinal);
        Assert.Matches(@"if \(\$flipped\.Code -eq 0\) \{ throw ", code);
        Assert.Matches(@"if \(\$missing\.Code -eq 0\) \{ throw ", code);
        Assert.Contains("Remove-Item -LiteralPath $victimPath -Force", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Release_proves_only_a_delta_that_exists_and_starts_the_composed_folder_only_after_a_green_proof()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var proof = StepById(yaml, "proof");
        var composed = StepById(yaml, "composed");

        // No delta folder: the step is skipped, not green. A folder alone is not enough either: publish.ps1 must have said delta=yes (a delta whose check could not end leaves files behind).
        Assert.Equal("steps.mode.outputs.mode != 'off' && steps.deltastatus.outputs.delta == 'yes' && hashFiles('dist/delta/SHA256.txt') != ''", StepKey(proof, "if"));
        Assert.Equal(StepKey(proof, "if"), StepKey(StepById(yaml, "deltaartifact"), "if"));
        Assert.Equal("steps.mode.outputs.mode != 'off' && steps.proof.outcome == 'success'", StepKey(composed, "if"));
        Assert.StartsWith("Start the composed folder", StepName(composed), StringComparison.Ordinal);
        Assert.Contains("PCM_VERIFY_FOLDER", CodeOf(composed), StringComparison.Ordinal);
        Assert.Contains("composed-$first", CodeOf(composed), StringComparison.Ordinal); // the newest base: N-1

        // The order: the one publish, the shipped zip, the proof, the composed start, the stale assets, the attach steps, the summary.
        var publish = IndexOfStep(yaml, PublishSteps(yaml).Single());
        var shipped = IndexOfStep(yaml, StepByName(yaml, "Start the shipped zip as an update does"));
        var summary = IndexOfStep(yaml, StepById(yaml, "summary"));
        var ordered = new[] { publish, IndexOfStep(yaml, proof), IndexOfStep(yaml, composed), IndexOfStep(yaml, StepById(yaml, "stale")), AttachSteps(yaml).Select(a => IndexOfStep(yaml, a)).Min(), summary };
        Assert.Equal(ordered.OrderBy(i => i).ToArray(), ordered);
        Assert.True(shipped > publish, "the shipped zip is started before the publish step has built it");
        Assert.Equal("always()", StepKey(StepById(yaml, "summary"), "if"));
    }

    // ------------------------------------------------------------------------------------------------------------------------- release.yml: limits and tokens

    [Fact]
    public void Release_gives_every_delta_step_a_limit_of_its_own_and_the_job_limit_covers_them_all()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var total = StepLimit(StepById(yaml, "mode"));
        foreach (var id in ReleaseDeltaIds)
        {
            var step = StepById(yaml, id);
            total += StepLimit(step);
            // tolerant in report and attach, a failure in gate; the stale step also runs in off and is tolerant there too (it is red only in gate)
            Assert.Equal(id == "stale" ? "${{ steps.mode.outputs.mode != 'gate' }}" : TolerantExpression, StepKey(step, "continue-on-error"));
        }

        // A limit of a job is the one failure continue-on-error cannot absorb: a step must reach its own limit before the job reaches its.
        var job = JobLimit(yaml, "  release:");
        // 40 of the build, the tests and the publish, 5 of the delta work inside the publish step (design 2.3), 10 of one BundleCheck call of the delta that hangs until publish.ps1 kills it
        // (the first such call ends the delta section, so there is never a second one), and the limits of the steps.
        Assert.True(job >= 40 + 5 + 10 + total, $"the job limit ({job}) is below 40 + 5 + 10 + the limits of the delta steps ({total})");

        // Only the delta steps are tolerant: the existing steps (build, tests, the one publish, the shipped zip) stay as they were.
        var tolerant = Steps(yaml).Where(s => CodeOf(s).Contains("continue-on-error", StringComparison.Ordinal)).Select(StepId).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(ReleaseDeltaIds.Order(StringComparer.Ordinal).ToArray(), tolerant);
    }

    [Fact]
    public void Release_steps_that_call_gh_have_a_token()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var callers = Steps(yaml).Where(s => Regex.IsMatch(CodeOf(s), @"\bgh\s")).ToArray();
        Assert.True(callers.Length >= 2, "the bases step and the stale step call gh");
        foreach (var step in callers)
        {
            Assert.Contains("GH_TOKEN: ${{ github.token }}", CodeOf(step), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_new_delta_steps_never_run_the_publish_script_start_a_folder_by_the_shipped_name_or_list_a_zip()
    {
        // The three original tests find their steps by what the code contains (publish.ps1, PCM_VERIFY_FOLDER, --list): a delta step must not be taken for one of them.
        foreach (var (file, ids) in new[] { ("release.yml", ReleaseDeltaIds), ("ci.yml", CiDeltaIds) })
        {
            var yaml = Read(".github", "workflows", file);
            foreach (var id in ids)
            {
                var code = CodeOf(StepById(yaml, id));
                Assert.DoesNotContain("--list", code, StringComparison.Ordinal);
                if (id != "deltapublish")
                {
                    Assert.DoesNotContain("publish.ps1", code, StringComparison.Ordinal);
                }

                if (id != "composed")
                {
                    Assert.DoesNotContain("PCM_VERIFY_FOLDER", code, StringComparison.Ordinal);
                }
            }
        }
    }

    // The files of a release are signed on the owner's PC before anybody sees them (docs/SIGNING.md): CI makes a draft only, and never touches a release people already have.
    [Fact]
    public void Release_makes_drafts_only_and_refuses_a_published_release_before_it_removes_or_attaches_anything()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        Assert.All(AttachSteps(yaml), attach => Assert.Matches(@"(?m)^          draft: true\s*$", CodeOf(attach)));

        var guard = StepById(yaml, "unpublished");
        Assert.Equal("github.ref_type == 'tag'", StepKey(guard, "if"));
        Assert.Equal("", StepKey(guard, "continue-on-error"));
        Assert.Contains("GH_TOKEN: ${{ github.token }}", CodeOf(guard), StringComparison.Ordinal);
        Assert.Contains("isDraft -ne $true) { throw", RunBody(guard), StringComparison.Ordinal);
        Assert.Equal(IndexOfStep(yaml, StepById(yaml, "stale")), IndexOfStep(yaml, guard) + 1);
        Assert.All(AttachSteps(yaml), attach => Assert.True(IndexOfStep(yaml, guard) < IndexOfStep(yaml, attach)));
        Assert.DoesNotContain("--draft=false", yaml, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------------- ci.yml

    // A real-data GUI smoke does not pass on a headless runner: every publish that verifies must also say -SmokeFakes (75c36c4). The third publish of ci.yml lacked it once.
    [Theory]
    [InlineData("ci.yml")]
    [InlineData("release.yml")]
    public void Every_publish_call_that_verifies_also_asks_for_the_smoke_with_fakes(string file)
    {
        var yaml = Read(".github", "workflows", file);
        var calls = 0;
        foreach (var step in Steps(yaml))
        {
            foreach (var line in CodeOf(step).Split('\n').Where(l => l.Contains("tools/publish.ps1", StringComparison.Ordinal)))
            {
                calls++;
                Assert.True(line.Contains("-SmokeFakes", StringComparison.Ordinal), $"{file}: the step '{StepName(step)}' calls publish.ps1 without -SmokeFakes: {line.Trim()}");
                Assert.True(line.Contains("-Verify", StringComparison.Ordinal), $"{file}: the step '{StepName(step)}' calls publish.ps1 without -Verify: {line.Trim()}");
            }
        }

        Assert.True(calls >= 1, $"{file} has no publish call");
    }

    [Fact]
    public void Ci_third_publish_makes_a_delta_in_gate_mode_names_the_programs_of_the_update_and_every_delta_step_gates()
    {
        var yaml = Read(".github", "workflows", "ci.yml");
        Assert.DoesNotContain("continue-on-error", CodeOf(yaml), StringComparison.Ordinal); // every PR gates, nothing is tolerated
        Assert.DoesNotContain(".conclusion", CodeOf(yaml), StringComparison.Ordinal);

        var publish = StepByName(yaml, "Publish with a delta (0.0.1 against 0.0.0)");
        Assert.Equal("deltapublish", StepId(publish));
        var code = CodeOf(publish);
        Assert.Contains("-DeltaBase \"$env:RUNNER_TEMP/dist-pwsh/PCMieru-0.0.0-win-x64.manifest.json\"", code, StringComparison.Ordinal);
        Assert.Matches(@"-DeltaMode\s+gate\b", code);
        Assert.Contains("-Version 0.0.1", code, StringComparison.Ordinal); // a real change: every stamped file differs

        // The assertions that make the delta REQUIRED: delta=yes, the four files, at least 10 and fewer than all, at most half of the full zip.
        var asserts = CodeOf(StepById(yaml, "deltaasserts"));
        foreach (var required in new[] { "PCMieru.Swap.exe", "PCMieru.exe", "PcMieru.Update.dll", "PCMieru.bundle.json" })
        {
            Assert.Contains($"'{required}'", asserts, StringComparison.Ordinal);
        }

        Assert.Contains("delta=no", asserts, StringComparison.Ordinal);
        Assert.Matches(@"\$count -lt 10 -or \$count -ge \$outerCount", asserts);
        Assert.Contains("$appBytes * 100 -gt $fullBytes * 50", asserts, StringComparison.Ordinal);

        // The proof's base is the expanded 0.0.0 zip of pwsh and its named step is the composed start; the order is the third publish, its assertions, the proof, the composed start.
        Assert.Contains("dist-pwsh/PCMieru-0.0.0-win-x64.zip", CodeOf(StepById(yaml, "proof")), StringComparison.Ordinal);
        var composed = StepById(yaml, "composed");
        Assert.Equal("Start the composed folder as an update does", StepName(composed));
        var order = new[] { "deltapublish", "deltaasserts", "proof", "composed" }.Select(id => IndexOfStep(yaml, StepById(yaml, id))).ToArray();
        Assert.Equal(order.OrderBy(i => i).ToArray(), order);
    }

    [Theory]
    [InlineData("ci.yml")]
    [InlineData("release.yml")]
    public void The_proof_step_clears_the_exit_code_of_its_failing_negative_controls_as_its_last_line(string workflow)
    {
        // The proof runs a native command that is meant to fail (the negative controls). pwsh gives a step the exit code of the last native command, so a proof that passed ended red on the first CI run.
        var code = CodeOf(StepById(Read(".github", "workflows", workflow), "proof")).TrimEnd();
        var last = code.Split((char)10)[^1].Trim();
        Assert.Equal("$global:LASTEXITCODE = 0", last);
        Assert.True(code.LastIndexOf("proof passed for the bases", StringComparison.Ordinal) < code.LastIndexOf("$global:LASTEXITCODE = 0", StringComparison.Ordinal), "the reset comes after the last native command");
    }

    [Fact]
    public void Ci_job_limit_covers_the_delta_steps_on_top_of_the_45_minutes_it_had()
    {
        var yaml = Read(".github", "workflows", "ci.yml");
        var total = CiDeltaIds.Sum(id => StepLimit(StepById(yaml, id)));
        var job = JobLimit(yaml, "  publish:");
        Assert.True(job >= 45 + total, $"the job limit ({job}) is below 45 + the limits of the delta steps ({total})");
    }

    // ------------------------------------------------------------------------------------------------------------------------- publish.ps1

    [Fact]
    public void Publish_cleans_up_the_delta_folder_asks_for_verify_and_ends_with_the_removal_of_its_work_folder_without_any_exit()
    {
        var script = Read("tools", "publish.ps1");
        var code = Lines(script).Where(l => !l.TrimStart().StartsWith('#') && l.Trim().Length > 0).ToArray();

        Assert.Contains(code, l => l.Contains("foreach ($path in @($work, $folder, $zip, $outerManifest, $hashList, $deltaDir, $deltaStatus))", StringComparison.Ordinal)); // an old delta\ cannot survive into the next run
        Assert.DoesNotContain(code, l => Regex.IsMatch(l, @"^\s*exit\b")); // an exit in the delta section would skip the removal of $work, and the BundleCheck built into it
        Assert.Equal("Remove-Item -LiteralPath $work -Recurse -Force", code[^1].Trim());
        Assert.Contains(code, l => l.Trim() == "if ($DeltaMode -ne 'off' -and -not $Verify) { throw '-DeltaMode requires -Verify' }");
        Assert.Matches(@"\[ValidateSet\('off',\s*'report',\s*'attach',\s*'gate'\)\]\[string\]\$DeltaMode = 'off'", script); // off is what a call without the switch does
        Assert.DoesNotContain("this-build", string.Join("\n", code), StringComparison.Ordinal);
        Assert.DoesNotContain("PartialFloor", string.Join("\n", code), StringComparison.Ordinal);

        // The delta subcommands are called through a function of their own: Invoke-BundleCheck always appends --floor full and is the only place that names a floor.
        Assert.Contains(code, l => l.StartsWith("function Invoke-BundleCheckTool", StringComparison.Ordinal));
    }

    // A hang of BundleCheck in the delta must end in a throw of the script (report and attach tolerate that), not at the limit of the job: the delta calls go through a process with a limit.
    [Fact]
    public void Publish_runs_every_bundlecheck_call_of_the_delta_under_a_limit_that_kills_the_process_and_throws()
    {
        var code = Lines(Read("tools", "publish.ps1")).Where(l => !l.TrimStart().StartsWith('#') && l.Trim().Length > 0).ToArray();

        string[] FunctionCode(string name)
        {
            var start = Array.FindIndex(code, l => l.StartsWith("function " + name + "(", StringComparison.Ordinal) || l.StartsWith("function " + name + " ", StringComparison.Ordinal));
            Assert.True(start >= 0, $"function {name} is not in publish.ps1");
            return code.Skip(start + 1).TakeWhile(l => l != "}").ToArray();
        }

        var process = string.Join("\n", FunctionCode("Invoke-BundleCheckProcess"));
        Assert.Contains("$process.WaitForExit(", process, StringComparison.Ordinal);
        Assert.Contains("$process.Kill()", process, StringComparison.Ordinal);
        Assert.Contains("throw \"BundleCheck did not end within", process, StringComparison.Ordinal);
        Assert.DoesNotContain("RedirectStandard", process, StringComparison.Ordinal); // nothing is read from a pipe: the output goes to the console as before, and no pipe can fill and hang the child

        // The delta's own subcommands never call the tool directly, and the call of Invoke-BundleCheck inside the delta section is the limited one.
        var tool = string.Join("\n", FunctionCode("Invoke-BundleCheckTool"));
        Assert.Contains("Invoke-BundleCheckProcess", tool, StringComparison.Ordinal);
        Assert.DoesNotContain("& $bundleCheck", tool, StringComparison.Ordinal);
        var section = FunctionCode("Invoke-DeltaSection");
        var calls = section.Where(l => l.Contains("Invoke-BundleCheck ", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(calls);
        Assert.All(calls, l => Assert.EndsWith(" -Limited", l, StringComparison.Ordinal));
        Assert.DoesNotContain("$deltaFailed", string.Join("\n", code), StringComparison.Ordinal); // written and never read: it was removed

        // M-1: Kill only asks for the end. The call waits for the process to be gone (its handle on delta\app.zip is what a later Remove-Item of delta\ trips on), and what it throws says what
        // really happened (m-3): stopped, not stoppable, or - when the process ended by itself at the moment of the limit - no throw at all, its exit code.
        var killAt = process.IndexOf("$process.Kill()", StringComparison.Ordinal);
        var waitAt = process.IndexOf("$process.WaitForExit(30000)", killAt, StringComparison.Ordinal);
        Assert.True(waitAt > killAt, "the process is not waited for after the Kill");
        Assert.Contains("$process.HasExited", process, StringComparison.Ordinal);
        Assert.Contains("return $process.ExitCode", process[waitAt..], StringComparison.Ordinal);
        Assert.Contains("and was stopped:", process, StringComparison.Ordinal);
        Assert.Contains("and could not be stopped:", process, StringComparison.Ordinal);
    }

    // M-1 (b) and m-1: a delta that failed in report or attach must neither stay in the reach of release.yml nor turn the step red through a native exit code left behind.
    [Fact]
    public void Publish_takes_a_failed_delta_out_of_the_reach_of_the_release_and_leaves_no_native_exit_code_behind()
    {
        var code = Lines(Read("tools", "publish.ps1")).Where(l => !l.TrimStart().StartsWith('#') && l.Trim().Length > 0).ToArray();
        var at = Array.FindIndex(code, l => l.Contains("$deltaReason = ", StringComparison.Ordinal));
        var end = Array.FindIndex(code, l => l.StartsWith("Remove-Item -LiteralPath $work", StringComparison.Ordinal));
        Assert.True(at >= 0 && end > at, "the catch of the delta section is not where it is expected");
        var tail = code[at..end];
        var text = string.Join("\n", tail);

        // The folder, then its hash list on its own, then the folder moved aside: in that order.
        var folder = Array.FindIndex(tail, l => l.Contains("Remove-Item -LiteralPath $deltaDir -Recurse -Force", StringComparison.Ordinal));
        var list = Array.FindIndex(tail, l => l.Contains("Remove-Item -LiteralPath $deltaHashList -Force", StringComparison.Ordinal));
        var aside = Array.FindIndex(tail, l => l.Contains("Rename-Item -LiteralPath $deltaDir -NewName ('delta.failed-' + [guid]::NewGuid().ToString('N'))", StringComparison.Ordinal));
        Assert.True(folder >= 0 && list > folder && aside > list, "the removal of the folder, of SHA256.txt and the move aside are not in that order");
        Assert.Contains("$deltaHashList = Join-Path $deltaDir 'SHA256.txt'", text, StringComparison.Ordinal);

        // The last statement of the catch, after every cleanup: the exit code of a native command that failed on the way (and that the mode tolerates) is cleared.
        // (then three closing braces: the catch, the else of the mode and the if of the section)
        Assert.Equal("$global:LASTEXITCODE = 0", tail[^4].Trim());
        Assert.All(tail[^3..], l => Assert.Equal("}", l.Trim()));
    }

    // M-1 (c) and (d): release.yml trusts the first line of delta-status.txt, not the presence of a folder.
    [Fact]
    public void Release_reads_the_delta_status_before_it_proves_or_attaches_and_the_summary_calls_a_contradiction_an_error()
    {
        var yaml = Read(".github", "workflows", "release.yml");
        var status = StepById(yaml, "deltastatus");
        var body = RunBody(status);
        Assert.Equal("steps.mode.outputs.mode != 'off'", StepKey(status, "if"));
        Assert.Contains("-TotalCount 1", body, StringComparison.Ordinal);
        Assert.Contains("$first[0] -ceq 'delta=yes'", body, StringComparison.Ordinal); // exactly, case-sensitive
        Assert.Contains("\"delta=$delta\"", body, StringComparison.Ordinal);
        Assert.StartsWith("$delta = 'no'", body.TrimStart(), StringComparison.Ordinal); // no file, no line, no error: no

        var publish = IndexOfStep(yaml, PublishSteps(yaml).Single());
        var at = IndexOfStep(yaml, status);
        Assert.True(publish < at && at < IndexOfStep(yaml, StepById(yaml, "proof")), "the status is read after the publish and before the proof");

        // Every step that decides by hashFiles also asks for the status; the attach pair asks too (they are complements, see the test of the attach).
        foreach (var step in Steps(yaml).Where(s => CodeOf(s).Contains("hashFiles(", StringComparison.Ordinal) && StepKey(s, "if").Contains("hashFiles(", StringComparison.Ordinal)))
        {
            Assert.Contains("steps.deltastatus.outputs.delta == 'yes'", StepKey(step, "if"), StringComparison.Ordinal);
        }

        var summary = StepById(yaml, "summary");
        var summaryCode = CodeOf(summary);
        Assert.Contains("DELTASTATUS_OUTPUT: ${{ steps.deltastatus.outputs.delta }}", summaryCode, StringComparison.Ordinal);
        var errorLine = RunBody(summary).Split('\n').Single(l => l.Contains("::error::", StringComparison.Ordinal));
        Assert.Contains("$env:DELTASTATUS_OUTPUT -ne 'yes'", errorLine, StringComparison.Ordinal);
        Assert.Contains("dist", errorLine, StringComparison.Ordinal);
        Assert.Contains("'delta'", errorLine, StringComparison.Ordinal);
    }
}

namespace PcMieru.Party;

/// <summary>The language of the window of Parts Life: the two its own text exists in (see <see cref="PartyArgs.ForLanguage"/> for the other languages).</summary>
internal enum PartyLanguage
{
    Ja,
    En,
}

/// <summary>What the command line of PCMieru.Party.exe asked for.</summary>
/// <param name="Language">From <c>--lang</c> (any language <see cref="PcMieru.Core.Strings.CheckSelectable"/> lets through); null = follow the UI language of the OS.</param>
/// <param name="Smoke">
/// <c>--smoke</c>: unattended. Every message goes to stderr instead of a box nobody can click, the window closes by itself after a short while,
/// "party smoke ok" is written to stdout and the exit code is 0.
/// </param>
/// <param name="ShotPath">
/// <c>--shot &lt;png&gt;</c>, valid only together with <c>--smoke</c>: after the first render the window is written as a PNG and the program exits 0.
/// </param>
/// <param name="ShotTab">
/// <c>--tab view|checks|data</c>, valid only together with <c>--shot</c>: that settings tab is opened before the shot is taken.
/// </param>
/// <param name="ImportPreview">
/// <c>--import-preview ready|repair|oldapp|hold|runswitch</c>, valid only together with <c>--smoke</c> (and usable with <c>--shot</c>): shows the dialog of the first start for that case with a made-up
/// plan (no engine, no file) and ends with "party smoke ok".
/// </param>
/// <param name="Logon">
/// <c>--logon</c>: this start comes from the Run key of the sign-in (DESIGN-C 3 item 5), not from a click. Not valid together with <c>--smoke</c>. The window has no minimized, hidden or tray state of its own
/// (it is a small window that stays out of the taskbar and keeps the place it was left at in its save), so a logon start is the same start as a normal one: the single-resident check, the first-start import
/// flow and the saved position are all unchanged. The flag only says where the start came from.
/// </param>
/// <param name="MeasureDir">
/// <c>--measure &lt;absolute folder&gt;</c>: a measuring start for tools/measure.ps1 (DESIGN-C 7, 8 step 7). The folder must be fully qualified (checked here, pure string work) and must already exist (checked by Main).
/// Not valid together with <c>--smoke</c>, <c>--logon</c>, <c>--shot</c>, <c>--tab</c> or <c>--import-preview</c>. The run keeps its state only in that folder, builds no sign-in store, shows no first-start import, takes its own
/// resident mutex name and stays open until the window is closed.
/// </param>
internal sealed record PartyOptions(PartyLanguage? Language, bool Smoke, string? ShotPath = null, PcMieru.Party.Ui.SettingsTab? ShotTab = null, PartyImportPreview? ImportPreview = null, bool Logon = false, string? MeasureDir = null);

/// <summary>The cases of <c>--import-preview</c>: the three-choice question for a save that is ready or needs repairs, the message for a running old product or a hold, and the sign-in question that follows an import.</summary>
internal enum PartyImportPreview
{
    Ready,
    Repair,
    OldApp,
    Hold,
    RunSwitch,
}

/// <summary>
/// Command line of PCMieru.Party.exe. Parsed by hand like the one of PCMieru.exe (src/PcMieru.Gui/Program.cs): <c>--lang</c> takes what <see cref="PcMieru.Core.Strings.CheckSelectable"/> accepts (today ja or en), an argument nobody knows is refused,
/// so a typo is never silently ignored. Pure string work: nothing here touches the file system, a window or a handle.
/// </summary>
internal static class PartyArgs
{
    /// <summary>
    /// The window of Parts Life has its text in Japanese and English only (<see cref="PartyLanguage"/>): Japanese gets Japanese, every other language that <c>--lang</c> accepts gets English,
    /// the same rule as the text of <c>get_windows_admin_guidance</c>. Whether a language may be named at all is decided by <see cref="PcMieru.Core.Strings.CheckSelectable"/>, not here.
    /// </summary>
    internal static PartyLanguage ForLanguage(PcMieru.Core.Language language) => language == PcMieru.Core.Language.Ja ? PartyLanguage.Ja : PartyLanguage.En;

    public static bool TryParse(string[] args, out PartyOptions options, out string problem)
    {
        PartyLanguage? language = null;
        var smoke = false;
        var logon = false;
        string? measure = null;
        string? shot = null;
        PcMieru.Party.Ui.SettingsTab? tab = null;
        PartyImportPreview? preview = null;
        problem = string.Empty;
        options = new PartyOptions(null, false);

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--lang":
                    // The same check as the command lines of pcmi and PCMieru.exe (PcMieru.Core.Strings.CheckSelectable), so the same words are accepted and refused for the same reasons; the pseudo-locale is not
                    // a language of this window (it has no table to pseudo-localize), so it is refused like an unknown word.
                    if (PcMieru.Core.Strings.CheckSelectable(i + 1 < args.Length ? args[++i] : null, allowPseudo: false, out var chosen) is { } languageProblem)
                    {
                        problem = "--lang " + languageProblem;
                        return false;
                    }

                    language = ForLanguage(chosen);
                    break;
                case "--smoke":
                    smoke = true;
                    break;
                case "--logon":
                    logon = true;
                    break;
                case "--measure":
                    measure = i + 1 < args.Length ? args[++i] : null;
                    if (string.IsNullOrWhiteSpace(measure) || !System.IO.Path.IsPathFullyQualified(measure))
                    {
                        problem = "--measure needs an absolute folder path";
                        return false;
                    }

                    break;
                case "--shot":
                    shot = i + 1 < args.Length ? args[++i] : null;
                    if (string.IsNullOrWhiteSpace(shot))
                    {
                        problem = "--shot needs a png path";
                        return false;
                    }

                    // A live file (state.json, a legacy save) must never be handed in as the shot: an absolute path that ends in .png, and Program creates it
                    // with CreateNew (it never overwrites). Pure string work.
                    if (!System.IO.Path.IsPathFullyQualified(shot) || !shot.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        problem = "--shot needs an absolute path that ends in .png";
                        return false;
                    }

                    break;
                case "--tab":
                    tab = (i + 1 < args.Length ? args[++i] : null)?.ToLowerInvariant() switch
                    {
                        "view" => PcMieru.Party.Ui.SettingsTab.View,
                        "checks" => PcMieru.Party.Ui.SettingsTab.Checks,
                        "data" => PcMieru.Party.Ui.SettingsTab.Data,
                        _ => null,
                    };
                    if (tab is null)
                    {
                        problem = "--tab must be view, checks or data (the Startup tab is not shown in Party)";
                        return false;
                    }

                    break;
                case "--import-preview":
                    preview = (i + 1 < args.Length ? args[++i] : null)?.ToLowerInvariant() switch
                    {
                        "ready" => PartyImportPreview.Ready,
                        "repair" => PartyImportPreview.Repair,
                        "oldapp" => PartyImportPreview.OldApp,
                        "hold" => PartyImportPreview.Hold,
                        "runswitch" => PartyImportPreview.RunSwitch,
                        _ => null,
                    };
                    if (preview is null)
                    {
                        problem = "--import-preview must be ready, repair, oldapp, hold or runswitch";
                        return false;
                    }

                    break;
                default:
                    problem = "unknown argument: " + args[i];
                    return false;
            }
        }

        if (measure is not null)
        {
            var with = smoke ? "--smoke" : logon ? "--logon" : shot is not null ? "--shot" : tab is not null ? "--tab" : preview is not null ? "--import-preview" : null;
            if (with is not null)
            {
                problem = "--measure is not valid together with " + with;
                return false;
            }
        }

        if (shot is not null && !smoke)
        {
            problem = "--shot is valid only together with --smoke";
            return false;
        }

        if (tab is not null && shot is null)
        {
            problem = "--tab is valid only together with --shot";
            return false;
        }

        if (preview is not null && !smoke)
        {
            problem = "--import-preview is valid only together with --smoke";
            return false;
        }

        if (logon && smoke)
        {
            problem = "--logon is not valid together with --smoke";
            return false;
        }

        options = new PartyOptions(language, smoke, shot, tab, preview, logon, measure);
        return true;
    }
}

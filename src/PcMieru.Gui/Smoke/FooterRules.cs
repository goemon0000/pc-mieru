using System.Text.RegularExpressions;

namespace PcMieru.Gui;

/// <summary>
/// Two rules about the status bar of the window, written once and used by the smoke run and the unit tests.
/// (1) The interval at which the display is read again is a setting and has one place, the settings page: no other part of the window has a control that sets it.
/// (2) The words "update" and "refresh" (更新) belong to updating the app. The status bar's own texts say "display" (表示) for reading the numbers again.
/// </summary>
internal static partial class FooterRules
{
    [GeneratedRegex(@"更新|\bupdat|\brefresh", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UpdateWords();

    /// <summary>Every control in the tree under <paramref name="root"/>, the root first.</summary>
    internal static IEnumerable<Control> Walk(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var inner in Walk(child))
            {
                yield return inner;
            }
        }
    }

    /// <summary>
    /// The parts of the window that can set the interval and are not the settings page's box: a control in the status bar that takes a value (box, spin box, slider), or any control whose list
    /// holds all the interval choices ("0.5 s", "1 s", "2 s", "5 s"), or that is named for the interval. Each is described by name and kind; none is expected.
    /// </summary>
    internal static IReadOnlyList<string> IntervalControlsOutsideSettings(MainForm form)
    {
        var settingsBox = (form.PageById("settings") as SettingsPage)?.IntervalBox;
        // A list that holds all the interval choices in one language ("0.5 s", "1 s", "2 s", "5 s"); a list of durations that happens to have one of them (the diagnosis's) is not one.
        var choiceSets = new[] { Language.Ja, Language.En }
            .Select(language => GuiSettings.IntervalChoices.Select(ms => Strings.Get("gui.interval." + ms, language)).ToArray())
            .ToArray();

        var found = new List<string>();
        foreach (var control in Walk(form))
        {
            if (ReferenceEquals(control, settingsBox))
            {
                continue;
            }

            var inStatusBar = control != form.StatusBar && IsUnder(control, form.StatusBar);
            var takesValue = control is ComboBox or ListControl or UpDownBase or TrackBar;
            var items = ItemsOf(control).Select(static item => item.ToString() ?? string.Empty).ToHashSet(StringComparer.Ordinal);
            var listsChoices = choiceSets.Any(set => set.All(items.Contains));
            var namedForInterval = control.Name.Contains("interval", StringComparison.OrdinalIgnoreCase) && control is not Label;
            if ((inStatusBar && takesValue) || listsChoices || namedForInterval)
            {
                found.Add($"{control.GetType().Name}:{control.Name}");
            }
        }

        return found;
    }

    /// <summary>The status bar's texts (<see cref="MainForm.FooterTexts"/>) in which "update", "refresh" or 更新 stands on its own, as they are in the language shown now.</summary>
    internal static IReadOnlyList<string> UpdateWordsInFooter(MainForm form) =>
        [.. form.FooterTexts().Where(static text => UpdateWords().IsMatch(text))];

    private static IEnumerable<object> ItemsOf(Control control) => control switch
    {
        ComboBox box => box.Items.Cast<object>(),
        ListBox list => list.Items.Cast<object>(),
        _ => [],
    };

    private static bool IsUnder(Control control, Control ancestor)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, ancestor))
            {
                return true;
            }
        }

        return false;
    }
}

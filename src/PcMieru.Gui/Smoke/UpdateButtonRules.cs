namespace PcMieru.Gui;

/// <summary>
/// The rules about the three buttons of the "Updates" section, written once for the smoke run (<c>update-buttons: ...</c>):
/// 今すぐ確認, 更新 and 更新内容をブラウザーで開く are always on the page, left to right in that order on one line, none over another, and in a given look
/// none of them changes its Left or Width from one state to the next; 更新 says why under it exactly when it is grey.
/// </summary>
internal static class UpdateButtonRules
{
    /// <summary>Where the buttons are (relative to the settings page, so scrolling does not count), and what 更新 says.</summary>
    internal sealed record Seen(Rectangle Check, Rectangle Apply, Rectangle Notes, bool AllVisible, bool ApplyEnabled, string ApplyReason, int Needed, int Room, int FirstTwo);

    internal static Seen Look(SettingsPage page)
    {
        page.PerformLayout();
        var (needed, room) = page.UpdateButtonRowWidths();
        var columns = page.UpdateButtonColumns;
        var firstTwo = columns.Count >= 2 ? columns[0].Column.Width + columns[0].Column.Margin.Horizontal + columns[1].Column.Width + columns[1].Column.Margin.Horizontal : needed;
        return new Seen(
            In(page, page.UpdateCheckNowButton),
            In(page, page.UpdateApplyButton),
            In(page, page.UpdateNotesButton),
            page.UpdateCheckNowButton.Visible && page.UpdateApplyButton.Visible && page.UpdateNotesButton.Visible,
            page.UpdateApplyButton.Enabled,
            page.UpdateApplyReasonText,
            needed,
            room,
            firstTwo);
    }

    /// <summary>
    /// The button's rectangle in the page's own coordinates, by adding up the Location of each parent on the way up.
    /// Not by mapping through the screen: on a runner with no interactive desktop the page has no window on screen and
    /// PointToScreen/PointToClient give back the point unchanged, which put every button at the start of its own column.
    /// </summary>
    internal static Rectangle In(Control page, Control button)
    {
        var x = 0;
        var y = 0;
        for (var c = button; c is not null && !ReferenceEquals(c, page); c = c.Parent)
        {
            x += c.Left;
            y += c.Top;
        }

        return new Rectangle(x, y, button.Width, button.Height);
    }

    /// <summary>What is wrong with one state on its own; empty when it is right.</summary>
    internal static IReadOnlyList<string> Problems(Seen seen)
    {
        var found = new List<string>();
        if (!seen.AllVisible)
        {
            found.Add("a button is not visible");
        }

        if (seen.Check.IntersectsWith(seen.Apply) || seen.Apply.IntersectsWith(seen.Notes) || seen.Check.IntersectsWith(seen.Notes))
        {
            found.Add($"buttons overlap ({seen.Check} {seen.Apply} {seen.Notes})");
        }

        if (!Before(seen.Check, seen.Apply) || !Before(seen.Apply, seen.Notes))
        {
            found.Add("the order is not 今すぐ確認, 更新, 更新内容");
        }

        // One line whenever the three columns fit the row (a margin of 4 px for rounding); when they do not, the third goes under, and the first two still share their line if they fit.
        // How narrow a window is does not depend on the state, so this is the same in every state of one look.
        var wholeLine = seen.Needed + 4 <= seen.Room;
        var topLine = wholeLine ? seen.Check.Top == seen.Apply.Top && seen.Apply.Top == seen.Notes.Top : seen.FirstTwo + 4 > seen.Room || seen.Check.Top == seen.Apply.Top;
        if (!topLine)
        {
            found.Add($"the buttons are not on one line while they fit (need {seen.Needed}px, room {seen.Room}px)");
        }

        if (seen.ApplyEnabled == (seen.ApplyReason.Length > 0))
        {
            found.Add(seen.ApplyEnabled ? "更新 is on and still says a reason" : "更新 is grey and says nothing");
        }

        return found;
    }

    /// <summary>a comes before b in reading order: wholly to its left, or wholly above it.</summary>
    private static bool Before(Rectangle a, Rectangle b) => a.Right <= b.Left || a.Bottom <= b.Top;

    /// <summary>
    /// What a swap of the buttons would break without any measuring (so it holds on a runner with no desktop too): the row holds the three columns in the order 今すぐ確認, 更新, 更新内容,
    /// each column holds its own button and the line under it, and the buttons are the three the page names.
    /// </summary>
    internal static IReadOnlyList<string> StructureProblems(SettingsPage page, string state)
    {
        var found = new List<string>();
        var columns = page.UpdateButtonColumns;
        var wanted = new Control[] { page.UpdateCheckNowButton, page.UpdateApplyButton, page.UpdateNotesButton };
        if (columns.Count != 3 || page.UpdateButtonRow is not { } row)
        {
            return ["the row of the three buttons is not there"];
        }

        for (var i = 0; i < 3; i++)
        {
            if (!ReferenceEquals(row.Controls[i], columns[i].Column))
            {
                found.Add($"column {i + 1} of the row is not the one that was built {i + 1}th");
            }

            if (!ReferenceEquals(columns[i].Button, wanted[i]) || !ReferenceEquals(columns[i].Column.Controls[0], wanted[i]) || !ReferenceEquals(columns[i].Column.Controls[1], columns[i].Reason))
            {
                found.Add($"column {i + 1} does not hold {(i == 0 ? "今すぐ確認" : i == 1 ? "更新" : "更新内容")} with its line under it");
            }

            if (!wanted[i].Visible)
            {
                found.Add($"button {i + 1} is not visible");
            }
        }

        // 更新 is on in the state that has a version to put in place, and grey in the ones that have none or are busy.
        bool? on = state switch { "candidate" => true, "ask" => false, "downloading" => false, _ => null };
        if (on is { } expected && page.UpdateApplyButton.Enabled != expected)
        {
            found.Add($"更新 is {(page.UpdateApplyButton.Enabled ? "on" : "grey")} in the state {state}");
        }

        return found;
    }

    /// <summary>What differs in this state from the first one seen in the same look: a button that moved left/right or changed its width.</summary>
    internal static IReadOnlyList<string> Moved(Seen first, Seen now)
    {
        var found = new List<string>();
        void Compare(string name, Rectangle was, Rectangle is_)
        {
            if (was.Left != is_.Left || was.Width != is_.Width)
            {
                found.Add($"{name} was at {was.Left}+{was.Width}, now at {is_.Left}+{is_.Width}");
            }
        }

        Compare("今すぐ確認", first.Check, now.Check);
        Compare("更新", first.Apply, now.Apply);
        Compare("更新内容", first.Notes, now.Notes);
        return found;
    }
}

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PcMieru.Gui;

internal enum ThemeMode
{
    System,
    Light,
    Dark,
}

internal sealed record Palette(
    Color Window,
    Color Surface,
    Color Text,
    Color TextDim,
    Color Accent,
    Color Border,
    Color Selection,
    Color SelectionText,
    Color TextDisabled,
    Color Good,
    Color Warning,
    Color Danger,
    Color ButtonBorder);

/// <summary>
/// Light/dark plumbing. Pages never hard-code a colour: they take it from <see cref="Palette"/> and are re-applied
/// through <see cref="Apply"/> whenever <see cref="Changed"/> fires (user choice or, in System mode, the Windows setting).
/// </summary>
internal sealed class ThemeService : IDisposable
{
    private static readonly Palette LightPalette = new(
        Window: Color.FromArgb(243, 243, 243),
        Surface: Color.White,
        Text: Color.FromArgb(28, 28, 28),
        TextDim: Color.FromArgb(86, 86, 86),
        Accent: Color.FromArgb(0, 95, 184),
        Border: Color.FromArgb(214, 214, 214),
        Selection: Color.FromArgb(204, 228, 247),
        SelectionText: Color.FromArgb(0, 0, 0),
        TextDisabled: Color.FromArgb(118, 118, 118),
        Good: Color.FromArgb(20, 118, 60),
        Warning: Color.FromArgb(158, 80, 0),
        Danger: Color.FromArgb(190, 28, 28),
        ButtonBorder: Color.FromArgb(214, 214, 214));

    private static readonly Palette DarkPalette = new(
        Window: Color.FromArgb(32, 32, 32),
        Surface: Color.FromArgb(43, 43, 43),
        Text: Color.FromArgb(240, 240, 240),
        TextDim: Color.FromArgb(192, 192, 192),
        Accent: Color.FromArgb(96, 165, 255),
        Border: Color.FromArgb(70, 70, 70),
        Selection: Color.FromArgb(0, 80, 140),
        SelectionText: Color.FromArgb(255, 255, 255),
        TextDisabled: Color.FromArgb(150, 150, 150),
        Good: Color.FromArgb(120, 214, 150),
        Warning: Color.FromArgb(255, 176, 96),
        Danger: Color.FromArgb(255, 140, 132),
        // The outline of a button. Border (70) on the window (32) is 1.7:1, so a button on the dark window was told from it only by its fill; 120 is over 3:1 against both the window and the button's own surface
        // (WCAG 2.1 1.4.11, the contrast a control's outline needs). The light theme keeps the border it had.
        ButtonBorder: Color.FromArgb(120, 120, 120));

    private readonly Func<bool> _systemIsDark;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> _hooked = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ButtonBase, object> _disabledHooked = new();
    private ThemeMode _mode;

    public ThemeService(ThemeMode mode = ThemeMode.System, Func<bool>? systemIsDark = null)
    {
        _mode = mode;
        _systemIsDark = systemIsDark ?? ReadSystemIsDark;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public event Action? Changed;

    public ThemeMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            Changed?.Invoke();
        }
    }

    public bool IsDark => _mode == ThemeMode.Dark || (_mode == ThemeMode.System && _systemIsDark());

    public Palette Palette => IsDark ? DarkPalette : LightPalette;

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    /// <summary>Paints a control tree. Safe to call again after every change; handles that do not exist yet are skipped.</summary>
    public void Apply(Control root)
    {
        var palette = Palette;
        ApplyTo(root, palette, topLevel: true);
        if (root is Form form && form.IsHandleCreated)
        {
            NativeTheme.SetDarkTitleBar(form.Handle, IsDark);
        }
    }

    private void ApplyTo(Control control, Palette palette, bool topLevel)
    {
        switch (control)
        {
            case Form or UserControl:
                control.BackColor = palette.Window;
                control.ForeColor = palette.Text;
                break;
            case ListView or TreeView or TextBoxBase or ListBox:
                control.BackColor = palette.Surface;
                control.ForeColor = palette.Text;
                if (control is TextBoxBase { } box)
                {
                    box.BorderStyle = BorderStyle.FixedSingle;
                }

                // Lists get dark headers from this; text boxes and list boxes get dark scroll bars.
                ApplyNativeTheme(control);
                break;
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = palette.ButtonBorder;
                button.BackColor = palette.Surface;
                button.ForeColor = palette.Text;
                HookDisabledText(button);
                break;
            case NumericUpDown or ComboBox:
                control.BackColor = palette.Surface;
                control.ForeColor = palette.Text;
                if (control is ComboBox)
                {
                    ApplyNativeTheme(control, combo: true);
                }

                break;
            case SplitContainer split:
                // The splitter bar takes the container's colour; the two panels get the window colour back.
                split.BackColor = palette.Border;
                split.ForeColor = palette.Text;
                split.Panel1.BackColor = palette.Window;
                split.Panel2.BackColor = palette.Window;
                split.Panel1.ForeColor = palette.Text;
                split.Panel2.ForeColor = palette.Text;
                break;
            default:
                // Reading BackColor and writing it back would freeze the ambient colour of the first theme that was applied.
                if (topLevel)
                {
                    control.BackColor = palette.Window;
                }
                else
                {
                    control.ResetBackColor();
                }

                control.ForeColor = palette.Text;
                break;
        }

        if (control is CheckBox check)
        {
            HookDisabledText(check);
        }

        if (control is ScrollableControl { AutoScroll: true })
        {
            ApplyNativeTheme(control); // the bars of a scrolling page or panel are native too
        }

        if (control is IThemed themed)
        {
            themed.ApplyTheme(palette);
        }

        foreach (Control child in control.Controls)
        {
            if (child is SplitterPanel)
            {
                // Painted by the SplitContainer case above; the children of the panel are still ours to paint.
                foreach (Control inner in child.Controls)
                {
                    ApplyTo(inner, palette, topLevel: false);
                }

                continue;
            }

            ApplyTo(child, palette, topLevel: false);
        }
    }

    /// <summary>Colours a context menu or any ToolStrip: a renderer that reads the palette, so dark mode is not half native.</summary>
    public void StyleMenu(ToolStrip strip)
    {
        var palette = Palette;
        strip.Renderer = new ToolStripProfessionalRenderer(new PaletteColors(palette)) { RoundedEdges = false };
        strip.BackColor = palette.Surface;
        strip.ForeColor = palette.Text;
        foreach (ToolStripItem item in strip.Items)
        {
            item.ForeColor = item.Enabled ? palette.Text : palette.TextDisabled;
            item.BackColor = palette.Surface;
            if (item is ToolStripMenuItem { HasDropDownItems: true } parent)
            {
                StyleMenu(parent.DropDown);
            }
        }
    }

    /// <summary>
    /// The colour a disabled button's label is painted in: the palette's disabled grey, except for the chosen side of a toggle
    /// (CPU / Memory while a check runs), which stays in the selection's own text colour so what is running is still read at a glance.
    /// </summary>
    internal static Color DisabledTextColor(Button button, Palette palette) =>
        button is ToggleButton { Checked: true } ? palette.SelectionText : palette.TextDisabled;

    /// <summary>
    /// A flat button that is disabled is painted by Windows with its own grey, which on the dark surface is nearly the
    /// background. The label is painted again in the palette's disabled colour (still clearly dimmer than an enabled one;
    /// see <see cref="DisabledTextColor"/> for the chosen side of a toggle).
    /// </summary>
    private void HookDisabledText(Button button)
    {
        if (_disabledHooked.TryGetValue(button, out _))
        {
            return;
        }

        _disabledHooked.Add(button, this);
        button.Paint += (_, e) =>
        {
            if (button.Enabled || button.Text.Length == 0)
            {
                return;
            }

            var palette = Palette;
            var border = Math.Max(1, button.FlatAppearance.BorderSize);
            var inner = new Rectangle(border, border, Math.Max(button.Width - (border * 2), 0), Math.Max(button.Height - (border * 2), 0));
            using (var back = new SolidBrush(button.BackColor))
            {
                e.Graphics.FillRectangle(back, inner);
            }

            DrawnText.Draw(
                button,
                e.Graphics,
                button.Text,
                button.Font,
                inner,
                DisabledTextColor(button, palette),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        };
    }

    /// <summary>
    /// A disabled check box has the same trouble as a disabled button: Windows makes its grey from the background, so on the dark
    /// window the words all but vanish. Only the words are painted again; the box itself stays as Windows drew it.
    /// </summary>
    private void HookDisabledText(CheckBox check)
    {
        if (_disabledHooked.TryGetValue(check, out _))
        {
            return;
        }

        _disabledHooked.Add(check, this);
        check.Paint += (_, e) =>
        {
            if (check.Enabled || check.Text.Length == 0)
            {
                return;
            }

            var words = CheckTextBounds(check);
            using (var back = new SolidBrush(check.BackColor))
            {
                e.Graphics.FillRectangle(back, words);
            }

            DrawnText.Draw(
                check,
                e.Graphics,
                check.Text,
                check.Font,
                words,
                Palette.TextDisabled,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | (check.UseMnemonic ? TextFormatFlags.HidePrefix : TextFormatFlags.NoPrefix));
        };
    }

    /// <summary>
    /// Where Windows puts the words of a check box: right of the 13-pixel box (at 100 %) and the three pixels it leaves beside it, one pixel above
    /// the middle. Measured on what it paints; a test compares the two, so that the words do not jump when the box is enabled.
    /// </summary>
    internal static Rectangle CheckTextBounds(CheckBox check)
    {
        var left = check.Padding.Left + check.LogicalToDeviceUnits(13) + 3;
        return new Rectangle(left, check.Padding.Top - 1, Math.Max(check.ClientSize.Width - left - check.Padding.Right, 0), Math.Max(check.ClientSize.Height - check.Padding.Vertical, 0));
    }

    /// <summary>
    /// Native theming needs a window handle; a page that has never been shown gets it when the handle appears. The hook is
    /// kept even when the handle is already there: changing ScrollBars or BorderStyle makes a new handle, without the theme.
    /// </summary>
    private void ApplyNativeTheme(Control control, bool combo = false)
    {
        if (control.IsHandleCreated)
        {
            NativeTheme.SetControlTheme(control.Handle, IsDark, combo);
        }

        if (_hooked.TryGetValue(control, out _))
        {
            return;
        }

        _hooked.Add(control, this);
        control.HandleCreated += (_, _) => NativeTheme.SetControlTheme(control.Handle, IsDark, combo);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_mode == ThemeMode.System && e.Category == UserPreferenceCategory.General)
        {
            Changed?.Invoke();
        }
    }

    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>A control that paints something ThemeService cannot reach through BackColor/ForeColor (owner-drawn parts).</summary>
internal interface IThemed
{
    void ApplyTheme(Palette palette);
}

internal static class NativeTheme
{
    private const int DwmUseImmersiveDarkMode = 20;

    public static void SetDarkTitleBar(IntPtr handle, bool dark)
    {
        var value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref value, sizeof(int));
    }

    public static void SetControlTheme(IntPtr handle, bool dark, bool combo = false) =>
        _ = SetWindowTheme(handle, dark ? (combo ? "DarkMode_CFD" : "DarkMode_Explorer") : (combo ? "CFD" : "Explorer"), null);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);
}

/// <summary>Menu colours taken from the palette (a ToolStrip does not follow DarkMode_Explorer).</summary>
internal sealed class PaletteColors : ProfessionalColorTable
{
    private readonly Palette _p;

    public PaletteColors(Palette palette)
    {
        _p = palette;
        UseSystemColors = false;
    }

    public override Color ToolStripDropDownBackground => _p.Surface;

    public override Color MenuBorder => _p.Border;

    public override Color MenuItemBorder => _p.Selection;

    public override Color MenuItemSelected => _p.Selection;

    public override Color MenuItemSelectedGradientBegin => _p.Selection;

    public override Color MenuItemSelectedGradientEnd => _p.Selection;

    public override Color ImageMarginGradientBegin => _p.Surface;

    public override Color ImageMarginGradientMiddle => _p.Surface;

    public override Color ImageMarginGradientEnd => _p.Surface;

    public override Color SeparatorDark => _p.Border;

    public override Color SeparatorLight => _p.Border;

    public override Color CheckBackground => _p.Selection;

    public override Color CheckSelectedBackground => _p.Selection;

    public override Color CheckPressedBackground => _p.Selection;
}

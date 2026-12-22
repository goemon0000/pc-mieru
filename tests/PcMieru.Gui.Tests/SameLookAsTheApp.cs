using System.Runtime.CompilerServices;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The app starts with visual styles and GDI text (ApplicationConfiguration.Initialize); a test process starts with neither, and then Windows paints controls another way:
/// the words of a disabled check box were readable in the tests and nearly invisible in the app. Set once, before the first control, so that no test depends on the order.
/// </summary>
internal static class SameLookAsTheApp
{
    [ModuleInitializer]
    internal static void Start()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
    }
}

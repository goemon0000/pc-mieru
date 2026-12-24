using System.Globalization;
using System.Reflection;
using PcMieru.Link;
using LinkState = PcMieru.Link.LinkState;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The real window with the real connection against a PC that was started from the USB drive (a virtual one in the lab). Nothing here runs unless
/// PCMIERU_LINK_LAB says where that PC is ("address port code") and PCMIERU_LINK_LAB_OUT names an empty folder for what the visit brings home.
/// What the PC does meanwhile (the cable, the keys for a permit) is done from outside, by following steps.log.
/// </summary>
public class LinkLabTests
{
    private static readonly string[] Lab = (Environment.GetEnvironmentVariable("PCMIERU_LINK_LAB") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    private static readonly string Out = Environment.GetEnvironmentVariable("PCMIERU_LINK_LAB_OUT") ?? string.Empty;
    private const int Minutes = 60_000;

    /// <summary>The virtual PC is at the end of a tunnel. Any other address is somebody's real PC, and nothing is ever erased there.</summary>
    private static readonly bool Virtual = Lab.Length > 0 && Lab[0] == "127.0.0.1";

    private sealed class LabFactAttribute : FactAttribute
    {
        public LabFactAttribute() => Skip = Lab.Length == 3 && Out.Length > 0 ? null : "Needs a PC started from the USB drive (PCMIERU_LINK_LAB).";
    }

    [LabFact]
    [Trait("Category", "RealMachine")]
    public void A_visit_to_a_PC_started_from_the_USB_drive()
    {
        Directory.CreateDirectory(Out);
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(Language.Ja);
            using var theme = new ThemeService(ThemeMode.Light);
            var root = Path.Combine(Out, "listing");
            var opened = new List<string>();
            using var dialog = new LinkPcsDialog(theme, Virtual ? ThroughTunnel : LinkedPcAdapter.ConnectAsync, opened.Add, root)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000),
            };
            dialog.Show();
            var messages = Find<TextBox>(dialog, "linkMessages");
            var last = string.Empty;

            // Follows the row and the messages while it waits, so that steps.log tells the whole visit.
            bool Until(Func<bool> condition, int timeout) => Ui.PumpUntil(() =>
            {
                var row = dialog.Pcs.Rows.Count == 0 ? null : dialog.Pcs.Rows[0];
                var now = (row is null ? "-" : dialog.Pcs.StateText(row)) + " | " + messages.Text.Trim().ReplaceLineEndings(" / ");
                if (now != last) Step(last = now);
                return condition();
            }, timeout);

            void Connect(string code)
            {
                Find<TextBox>(dialog, "linkAddress").Text = Lab[0];
                Find<TextBox>(dialog, "linkPort").Text = Lab[1];
                Find<TextBox>(dialog, "linkCode").Text = code;
                Find<Button>(dialog, "linkConnect").PerformClick();
            }

            var wrong = (Lab[2][0] == '1' ? "2" : "1") + Lab[2][1..];
            Connect(wrong);
            Assert.True(Until(() => messages.TextLength > 0, Minutes));
            Assert.Contains(LinkPcs.ErrorText(LinkError.WrongCode), messages.Text);
            Assert.Empty(dialog.Pcs.Rows);
            Shot(dialog, "1-wrong");

            Connect(Lab[2]);
            Assert.True(Until(() => dialog.Pcs.Rows is [{ Connected: true, Pc.Status: not null }], Minutes));
            var row = dialog.Pcs.Rows[0];
            Step($"CONNECTED {row.Name} {row.Pc!.Info.Mode} {row.Pc.Info.Version} [{string.Join(", ", row.Pc.Info.Modules.Select(m => m.Key))}]");
            Shot(dialog, "2-connected");
            var lost = 0;
            row.Pc.Changed += () => { if (row.Pc is { State: LinkState.Reconnecting }) Interlocked.Increment(ref lost); };

            Assert.True(Virtual || !row.Erases, "A real PC that was started to erase drives: not touched.");
            if (row.Erases) Erase(dialog, row, Until, root);
            else Check(dialog, row, Until, opened);

            Assert.True(row.Connected);
            Step($"END, times seen reconnecting: {lost}");
            dialog.Close();
        });
    }

    /// <summary>
    /// The product does not connect to this PC itself, and the lab's PC is at the end of a tunnel that ends here. Everything else is as in the product;
    /// by reflection, so that the product gives no test of the window a way around its own check.
    /// </summary>
    private static async Task<ILinkPc> ThroughTunnel(string address, int port, string code, LinkLanguage language, CancellationToken ct)
    {
        const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var type = typeof(LinkedPc).Assembly.GetType("PcMieru.Link.LinkSettings", throwOnError: true)!;
        var settings = Activator.CreateInstance(type)!;
        type.GetProperty("AllowLoopback")!.SetValue(settings, true);
        var connect = typeof(LinkedPc).GetMethod("ConnectAsync", Hidden, [typeof(string), typeof(int), typeof(string), typeof(LinkLanguage), type, typeof(CancellationToken)])!;
        var pc = await (Task<LinkedPc>)connect.Invoke(null, [address, port, code, language, settings, ct])!;
        return (ILinkPc)typeof(LinkedPcAdapter).GetConstructor(Hidden, [typeof(LinkedPc)])!.Invoke([pc]);
    }

    private static void Check(LinkPcsDialog dialog, LinkRow row, Func<Func<bool>, int, bool> until, List<string> opened)
    {
        // Somebody may have measured, or cancelled, at a real PC before this visit.
        if (!Virtual || row.Pc!.Status is not { Measured: true })
        {
            Find<Button>(dialog, "linkStartAll").PerformClick();
            Assert.True(until(() => row.Pc!.Status!.Job is { Fraction: > 0 }, 3 * Minutes));
            Step("RUNNING");
            Shot(dialog, "3-running");
        }

        Assert.True(until(() => row.Connected && row.Pc!.Status is { Job: null, Measured: true, Busy: false, Saved: true }, (Virtual ? 25 : 90) * Minutes));
        Step("MEASURED " + string.Join(", ", row.Pc!.Status!.Records.Select(r => r.Key + "=" + r.Value)));
        Shot(dialog, "4-measured");

        LinkPicture? picture = null;
        dialog.ShowPicture = (_, p) => picture = p;
        // The other PC still shows the number to type in, and that screen is never copied. Somebody presses "back" there.
        Find<Button>(dialog, "linkPicture").PerformClick();
        Step("WAITING FOR ANOTHER SCREEN");
        var next = Environment.TickCount64 + 5000; // short-wait-ok: how often to look, not a limit
        var copied = until(
            () =>
            {
                if (picture is null && Environment.TickCount64 > next)
                {
                    next = Environment.TickCount64 + 5000; // short-wait-ok: how often to look, not a limit
                    Find<Button>(dialog, "linkPicture").PerformClick();
                }

                return picture is not null;
            },
            5 * Minutes);
        // Nobody may be sitting at a real PC. The lists are still worth fetching then.
        Assert.True(copied || !Virtual);
        Step(copied ? "PICTURE" : "NO PICTURE");
        if (picture is not null)
        {
            File.WriteAllBytes(Path.Combine(Out, "picture.png"), picture.Png);
            using var decoded = LinkPictureDialog.Decode(picture.Png);
            Assert.NotNull(decoded);
        }

        foreach (var time in new[] { 1, 2 })
        {
            Find<Button>(dialog, "linkListing").PerformClick();
            Assert.True(until(() => opened.Count == time && !row.Saving, 5 * Minutes));
            Step("LISTING " + string.Join(", ", Directory.EnumerateFiles(opened[^1], "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(opened[^1], f))));
        }

        Assert.NotEqual(opened[0], opened[1]);
        Shot(dialog, "5-listing");
    }

    private static void Erase(LinkPcsDialog dialog, LinkRow row, Func<Func<bool>, int, bool> until, string root)
    {
        var erase = Find<Button>(dialog, "linkErase");
        Assert.False(erase.Enabled);
        Assert.False(Find<Button>(dialog, "linkStartAll").Enabled);
        Step("WAITING FOR A PERMIT");
        Assert.True(until(() => erase.Enabled, 15 * Minutes));
        Shot(dialog, "3-permit");

        var press = "linkEraseNo";
        dialog.AskErase = confirm =>
        {
            confirm.StartPosition = FormStartPosition.Manual;
            confirm.Location = new Point(-24000, -24000);
            confirm.Show();
            Step("ASKED " + string.Join(" / ", Descendants(confirm).Where(c => c.Name.StartsWith("linkErase_", StringComparison.Ordinal)).Select(c => c.Text)));
            Shot(confirm, "4-confirm");
            Find<Button>(confirm, press).PerformClick();
            var result = confirm.DialogResult;
            confirm.Hide();
            return result;
        };
        erase.PerformClick();
        Assert.Null(row.Used);
        Assert.True(until(() => erase.Enabled && row.Pc!.Status!.Job is null, Minutes));
        press = "linkEraseOk";
        erase.PerformClick();
        Assert.True(until(() => row.Pc!.Status!.Job is { Fraction: > 0 }, 3 * Minutes));
        Step("ERASING");
        Shot(dialog, "5-erasing");
        Assert.True(until(() => row.Connected && row.Pc!.Status is { Job: null, Busy: false, Saved: true, Erase: { Running: null, Done.Count: > 0 } }, 25 * Minutes));
        Step("ERASED");
        Shot(dialog, "6-erased");
        Assert.False(erase.Enabled);

        dialog.ChooseFolder = _ => root;
        Find<Button>(dialog, "linkRecords").PerformClick();
        Assert.True(until(() => Directory.Exists(root) && !row.Saving && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any(), 3 * Minutes));
        Step("RECORDS " + string.Join(", ", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f))));
    }

    private static T Find<T>(Control parent, string name) where T : Control => Assert.IsAssignableFrom<T>(Assert.Single(parent.Controls.Find(name, true)));

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));

    private static void Step(string text) =>
        File.AppendAllText(Path.Combine(Out, "steps.log"), DateTime.Now.ToString("HH:mm:ss.f ", CultureInfo.InvariantCulture) + text + Environment.NewLine);

    private static void Shot(Form form, string name)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(Out, name + ".png"));
    }
}

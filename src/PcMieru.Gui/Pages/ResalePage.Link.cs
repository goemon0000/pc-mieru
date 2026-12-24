using PcMieru.Link;

namespace PcMieru.Gui;

internal sealed partial class ResalePage
{
    private void OpenLink()
    {
        using var dialog = new LinkPcsDialog(Context.Theme, LinkedPcAdapter.ConnectAsync, ShellActions.OpenFolder, ListingFolder.DefaultRoot);
        dialog.ShowDialog(FindForm());
    }
}

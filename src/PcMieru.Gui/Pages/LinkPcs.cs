using System.Text;
using PcMieru.Core.Resale;
using PcMieru.Link;
using LinkState = PcMieru.Link.LinkState;

namespace PcMieru.Gui;

/// <summary>One connected PC, as the window uses it. <see cref="LinkedPc"/> cannot be made without a real connection, so tests put a fake here.</summary>
internal interface ILinkPc : IAsyncDisposable
{
    LinkInfo Info { get; }
    LinkStatus? Status { get; }
    LinkState State { get; }
    LinkError? Error { get; }

    /// <summary>The status or the state changed. Raised on a pool thread.</summary>
    event Action? Changed;

    Task StartAsync(string what);
    Task CancelAsync();
    Task<LinkPicture> PictureAsync();
    Task<ListingResult> SaveListingAsync(string root);
}

internal delegate Task<ILinkPc> LinkConnector(string address, int port, string code, LinkLanguage language, CancellationToken ct);

internal sealed class LinkedPcAdapter : ILinkPc
{
    private readonly LinkedPc _pc;

    private LinkedPcAdapter(LinkedPc pc)
    {
        _pc = pc;
        pc.StatusChanged += _ => Changed?.Invoke();
        pc.StateChanged += (_, _) => Changed?.Invoke();
    }

    public static async Task<ILinkPc> ConnectAsync(string address, int port, string code, LinkLanguage language, CancellationToken ct) =>
        new LinkedPcAdapter(await LinkedPc.ConnectAsync(address, port, code, language, ct));

    public LinkInfo Info => _pc.Info;
    public LinkStatus? Status => _pc.Status;
    public LinkState State => _pc.State;
    public LinkError? Error => _pc.Error;

    public event Action? Changed;

    public Task StartAsync(string what) => _pc.StartAsync(what);
    public Task CancelAsync() => _pc.CancelAsync();
    public Task<LinkPicture> PictureAsync() => _pc.PictureAsync();
    public Task<ListingResult> SaveListingAsync(string root) => _pc.SaveListingAsync(root);
    public ValueTask DisposeAsync() => _pc.DisposeAsync();
}

internal sealed class LinkRow(string address, string code)
{
    public string Address { get; } = address;

    /// <summary>Kept only to show which screen this row is; never saved or logged.</summary>
    public string Code { get; } = code;

    public ILinkPc? Pc { get; set; }
    public CancellationTokenSource Connecting { get; } = new();
    public bool Saving { get; set; }
    public bool Removed { get; set; }
    public bool ToldClosed { get; set; }

    public bool Connected => Pc is { State: LinkState.Connected };

    public string Name
    {
        get
        {
            var vendor = Pc?.Info.Vendor?.Trim();
            var product = Pc?.Info.Product?.Trim();
            if (string.IsNullOrEmpty(product))
            {
                return Address;
            }

            return string.IsNullOrEmpty(vendor) || product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : vendor + " " + product;
        }
    }
}

/// <summary>
/// The list of connected PCs and what can be asked of them, without a window. Everything runs on the window's thread;
/// what arrives on other threads goes through <c>post</c>. One PC's failure is said and goes no further.
/// </summary>
internal sealed class LinkPcs(LinkConnector connect, Action<Action> post, Action<string> openFolder, string listingRoot) : IDisposable
{
    private readonly List<LinkRow> _rows = [];
    private bool _closed;

    public IReadOnlyList<LinkRow> Rows => _rows;

    public event Action? Changed;

    /// <summary>A sentence for the person (a failure, or what was made).</summary>
    public event Action<string>? Said;

    /// <summary>True when the PC was added.</summary>
    public async Task<bool> ConnectAsync(string address, string port, string code)
    {
        if (_closed)
        {
            return false;
        }

        address = Typed(address);
        code = Typed(code);
        if (!int.TryParse(Typed(port), out var number))
        {
            Say(ErrorText(LinkError.BadPort));
            return false;
        }

        var row = new LinkRow(address, code);
        _rows.Add(row);
        Changed?.Invoke();
        try
        {
            var language = Strings.Current == Language.Ja ? LinkLanguage.Japanese : LinkLanguage.English;
            var pc = await connect(address, number, code, language, row.Connecting.Token);
            if (row.Removed)
            {
                Discard(pc);
                return false;
            }

            row.Pc = pc;
            pc.Changed += () => post(Refresh);
            Refresh();
            return true;
        }
        catch (Exception e)
        {
            if (!row.Removed)
            {
                _rows.Remove(row);
                Changed?.Invoke();
                Say(address + ": " + FailureText(e));
            }

            return false;
        }
    }

    public Task StartAsync(IEnumerable<LinkRow> rows) => EachAsync(rows, pc => pc.StartAsync("all"));

    public Task CancelAsync(LinkRow row) => EachAsync([row], pc => pc.CancelAsync());

    public async Task<LinkPicture?> PictureAsync(LinkRow row)
    {
        LinkPicture? picture = null;
        await EachAsync([row], async pc => picture = await pc.PictureAsync());
        return _closed || row.Removed ? null : picture;
    }

    /// <summary>One folder per PC. One PC opens its own folder; several open the folder above them, once.</summary>
    public async Task SaveAsync(IReadOnlyList<LinkRow> rows, bool several)
    {
        var made = new List<string>();
        await Task.WhenAll(rows.Where(r => r.Connected && !r.Saving).ToArray().Select(async row =>
        {
            row.Saving = true;
            Changed?.Invoke();
            await EachAsync([row], async pc =>
            {
                var result = await pc.SaveListingAsync(listingRoot);
                made.Add(result.Folder);
                if (!_closed)
                {
                    Say(Report(row.Name, result));
                }
            });
            row.Saving = false;
            if (!_closed)
            {
                Changed?.Invoke();
            }
        }));

        if (_closed || made.Count == 0)
        {
            return;
        }

        try
        {
            openFolder(several ? listingRoot : made[0]);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Say(Strings.Get("gui.link.listing.openFailed"));
        }
    }

    public void Remove(LinkRow row)
    {
        if (!_rows.Remove(row))
        {
            return;
        }

        Drop(row);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        foreach (var row in _rows)
        {
            Drop(row);
        }

        _rows.Clear();
    }

    public string StateText(LinkRow row)
    {
        if (row.Pc is not { } pc)
        {
            return Strings.Get("gui.link.state.connecting");
        }

        if (pc.State == LinkState.Reconnecting)
        {
            return Strings.Get("gui.link.state.reconnecting");
        }

        if (pc.State == LinkState.Closed)
        {
            return Strings.Get("gui.link.state.closed");
        }

        if (row.Saving)
        {
            return Strings.Get("gui.link.state.saving");
        }

        var status = pc.Status;
        if (status?.Job is { } job)
        {
            // The first line of the other PC's progress text is "n/m  item".
            var item = job.Text.Split('\n')[0].Trim();
            return item.Length == 0 ? Strings.Get("gui.link.state.running")
                : Strings.Format("gui.link.state.runningItem", Fmt.Dict(("item", item)));
        }

        return Strings.Get(status switch
        {
            { Busy: true } => "gui.link.state.busy",
            { Records.Count: > 0 } => "gui.link.state.finished",
            _ => "gui.link.state.connected",
        });
    }

    public static string ErrorText(LinkError error)
    {
        var name = error.ToString();
        return Strings.Get("gui.link.error." + char.ToLowerInvariant(name[0]) + name[1..]);
    }

    private static string FailureText(Exception e) => e is LinkException link ? ErrorText(link.Error) : Strings.Get("gui.link.error.other");

    // Full-width digits and dots from a Japanese IME, and the spaces of a number read aloud in groups.
    private static string Typed(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)));

    private static string Report(string name, ListingResult result)
    {
        var text = new StringBuilder(name).Append(": ")
            .Append(Strings.Format("gui.link.listing.done", Fmt.Dict(("folder", Path.GetFileName(result.Folder)))));
        if (result.Missing.Count > 0)
        {
            text.Append('\n').Append(Strings.Get("gui.link.listing.missing"));
            foreach (var missing in result.Missing)
            {
                var reason = missing.Reason.ToString();
                text.Append("\n  ").Append(missing.Name).Append("  ")
                    .Append(Strings.Get("gui.link.missing." + char.ToLowerInvariant(reason[0]) + reason[1..]));
            }
        }

        if (result.ConditionState == ListingCondition.Rejected)
        {
            text.Append('\n').Append(Strings.Get("gui.link.listing.rejected"));
            if (result.ConditionError is { } code)
            {
                text.Append('\n').Append(ResaleStrings.Error(code, Strings.Current));
            }
        }

        if (!result.HasText)
        {
            text.Append('\n').Append(Strings.Get("gui.link.listing.noText"));
        }

        if (!result.HasCard)
        {
            text.Append('\n').Append(Strings.Get("gui.link.listing.noCard"));
        }

        return text.ToString();
    }

    private async Task EachAsync(IEnumerable<LinkRow> rows, Func<ILinkPc, Task> ask) =>
        await Task.WhenAll(rows.ToArray().Select(async row =>
        {
            if (_closed || row.Removed || row.Pc is not { } pc)
            {
                return;
            }

            try
            {
                await ask(pc);
            }
            catch (Exception e)
            {
                if (!_closed && !row.Removed)
                {
                    Say(row.Name + ": " + FailureText(e));
                }
            }
        }));

    private void Refresh()
    {
        if (_closed)
        {
            return;
        }

        foreach (var row in _rows)
        {
            if (row.Pc is { State: LinkState.Closed } pc && !row.ToldClosed)
            {
                row.ToldClosed = true;
                Say(row.Name + ": " + ErrorText(pc.Error ?? LinkError.Closed));
            }
        }

        Changed?.Invoke();
    }

    private void Say(string text)
    {
        if (!_closed)
        {
            Said?.Invoke(text);
        }
    }

    private static void Drop(LinkRow row)
    {
        row.Removed = true;
        row.Connecting.Cancel();
        if (row.Pc is { } pc)
        {
            Discard(pc);
        }
    }

    // Off the window's thread and not waited for: closing the window or the app must not wait for the other PC.
    private static void Discard(ILinkPc pc) => _ = Task.Run(async () =>
    {
        try
        {
            await pc.DisposeAsync();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or LinkException)
        {
        }
    });
}

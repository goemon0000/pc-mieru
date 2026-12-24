using System.Globalization;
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
    Task EraseAsync(LinkPermit permit);
    Task<RecordsResult> SaveRecordsAsync(string folder);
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
    public Task EraseAsync(LinkPermit permit) => _pc.EraseAsync(permit);
    public Task<RecordsResult> SaveRecordsAsync(string folder) => _pc.SaveRecordsAsync(folder);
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

    /// <summary>The erase request is out and not answered yet.</summary>
    public bool Sending { get; set; }

    /// <summary>Started for erasing: it takes no checks and has no listing folder.</summary>
    public bool Erases => Pc?.Info.Mode == LinkMode.Erase;

    /// <summary>The permit that was used here. The state shows it until the next answer comes.</summary>
    public string? Used { get; set; }

    /// <summary>Finished erasures whose warnings were said.</summary>
    public HashSet<LinkErased> Warned { get; } = [];

    /// <summary>The leave to erase that this PC gives right now, or null.</summary>
    public LinkPermit? Permit => Erases && Connected && !Sending && Pc?.Status?.Erase?.Permit is { } p && p.Id != Used ? p : null;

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

    public Task StartAsync(IEnumerable<LinkRow> rows) => EachAsync(rows.Where(r => !r.Erases), pc => pc.StartAsync("all"));

    public Task CancelAsync(LinkRow row) => row.Erases ? Task.CompletedTask : EachAsync([row], pc => pc.CancelAsync());

    /// <summary>
    /// Sends the permit the person was shown, and only while it is still the one the PC gives: a newer one is never used in its place.
    /// </summary>
    public async Task EraseAsync(LinkRow row, LinkPermit shown)
    {
        if (_closed || row.Removed)
        {
            return;
        }

        if (row.Permit is not { } now || now.Id != shown.Id || now.Drive != shown.Drive)
        {
            Say(row.Name + ": " + ErrorText(LinkError.NotAllowed));
            return;
        }

        row.Sending = true;
        Changed?.Invoke();
        await EachAsync([row], async pc =>
        {
            row.Used = shown.Id;
            try
            {
                await pc.EraseAsync(shown);
            }
            catch (LinkException e) when (e.Error != LinkError.StartUnknown)
            {
                row.Used = null; // it did not start
                throw;
            }

            if (!_closed)
            {
                Say(row.Name + ": " + Strings.Get("gui.link.erase.started"));
            }
        });
        row.Sending = false;
        if (!_closed)
        {
            Changed?.Invoke();
        }
    }

    public async Task SaveRecordsAsync(LinkRow row, string folder)
    {
        if (!row.Erases || !row.Connected || row.Saving)
        {
            return;
        }

        string? made = null;
        row.Saving = true;
        Changed?.Invoke();
        await EachAsync([row], async pc =>
        {
            var result = await pc.SaveRecordsAsync(folder);
            made = result.Written.Count + result.Kept.Count > 0 ? result.Folder : null;
            Say(RecordsReport(row.Name, result));
        });
        row.Saving = false;
        if (_closed)
        {
            return;
        }

        Changed?.Invoke();
        if (made is not null)
        {
            Open(made);
        }
    }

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
        await Task.WhenAll(rows.Where(r => r.Connected && !r.Saving && !r.Erases).ToArray().Select(async row =>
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

        Open(several ? listingRoot : made[0]);
    }

    private void Open(string folder)
    {
        try
        {
            openFolder(folder);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Say(Strings.Format("gui.link.listing.openFailed", Fmt.Dict(("folder", folder))));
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

        // Before all that follows, also without a connection: it is not over, and the PC must stay on.
        if (pc.Status?.Erase is { Running: null } erase
            && erase.Done.FirstOrDefault(d => d.Warnings.HasFlag(LinkEraseWarnings.StillRunning)) is { } still)
        {
            return Strings.Format("gui.link.state.eraseStill", Fmt.Dict(("model", Model(still.Drive))));
        }

        if (pc.State == LinkState.Reconnecting)
        {
            return Strings.Get("gui.link.state.reconnecting");
        }

        if (pc.State == LinkState.Closed)
        {
            return Strings.Get("gui.link.state.closed");
        }

        if (row.Erases)
        {
            return row.Saving ? Strings.Get("gui.link.state.savingRecords") : EraseText(row, pc.Status);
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

    // A verdict is never left out: "finished" alone would read as success after a failure.
    private static string EraseText(LinkRow row, LinkStatus? status)
    {
        if (status?.Erase is not { } erase)
        {
            return Strings.Get("gui.link.state.eraseUnknown");
        }

        if (erase.Running is not null)
        {
            var job = status.Job is { What: "erase" } j ? j : null;
            // Not 100 before there is a verdict.
            var progress = job?.Fraction is { } f ? UnitText.With("core.unit.percent", Math.Min(99, (int)(f * 100)).ToString(CultureInfo.InvariantCulture))
                : job?.Text.Split('\n')[0].Trim();
            return string.IsNullOrEmpty(progress) ? Strings.Get("gui.link.state.erasing")
                : Strings.Format("gui.link.state.erasingProgress", Fmt.Dict(("progress", progress)));
        }

        if (row.Sending || erase.Permit is { } sent && sent.Id == row.Used)
        {
            return Strings.Get("gui.link.state.eraseSent");
        }

        if (erase.Permit is { } permit)
        {
            return Strings.Format("gui.link.state.eraseReady", Fmt.Dict(("model", Model(permit.Drive))));
        }

        if (erase.Done.Count == 0)
        {
            return Strings.Get("gui.link.state.eraseWaiting");
        }

        var (model, verdict) = (Model(erase.Done[^1].Drive), VerdictText(erase.Done[^1].Verdict));
        var others = erase.Done.SkipLast(1).Count(d => d.Verdict != LinkVerdict.Completed);
        return others == 0 ? Strings.Format("gui.link.state.erased", Fmt.Dict(("model", model), ("verdict", verdict)))
            : Strings.Format("gui.link.state.erasedOthers", Fmt.Dict(("model", model), ("verdict", verdict), ("others", others.ToString(CultureInfo.InvariantCulture))));
    }

    private static string VerdictText(LinkVerdict verdict) => Strings.Get("gui.link.verdict." + Camel(verdict.ToString()));

    public static string Model(LinkDrive drive) => drive.Model ?? Strings.Get("gui.link.erase.unknownModel");

    /// <summary>The method in the words of the USB screen. The names of the standards are the same in every language.</summary>
    public static string MethodText(string? method) => method switch
    {
        "nvme-sanitize-block" => "NVMe Sanitize (Block Erase)",
        "nvme-sanitize-crypto" => "NVMe Sanitize (Crypto Erase)",
        "nvme-format" => "NVMe Format (User Data Erase)",
        "ata-sanitize-block" => "SATA SANITIZE BLOCK ERASE",
        "ata-sanitize-crypto" => "SATA SANITIZE CRYPTO SCRAMBLE",
        "ata-sanitize-overwrite" => Strings.Get("gui.link.method.ataOverwrite"),
        "ata-secure-erase" => Strings.Get("gui.link.method.ataSecureErase"),
        "emmc-secure-erase" => Strings.Get("gui.link.method.emmc"),
        "overwrite" => Strings.Get("gui.link.method.overwrite"),
        _ => Strings.Get("gui.link.erase.unknown"),
    };

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    public static string ErrorText(LinkError error) => Strings.Get("gui.link.error." + Camel(error.ToString()));

    private static string FailureText(Exception e) => e is LinkException link ? ErrorText(link.Error) : Strings.Get("gui.link.error.other");

    // Full-width digits and dots from a Japanese IME, and the spaces of a number read aloud in groups.
    private static string Typed(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)));

    private static string Report(string name, ListingResult result)
    {
        var text = new StringBuilder(name).Append(": ")
            .Append(Strings.Format("gui.link.listing.done", Fmt.Dict(("folder", Path.GetFileName(result.Folder)))));
        if (result.Missing.Count > 0)
        {
            AppendMissing(text, result.Missing);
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

    private static string RecordsReport(string name, RecordsResult result)
    {
        var text = new StringBuilder(name).Append(": ");
        if (result.Written.Count + result.Kept.Count + result.Missing.Count == 0)
        {
            return text.Append(Strings.Get("gui.link.records.none")).ToString();
        }

        text.Append(Strings.Format("gui.link.records.done", Fmt.Dict(
            ("written", result.Written.Count.ToString(CultureInfo.InvariantCulture)),
            ("kept", result.Kept.Count.ToString(CultureInfo.InvariantCulture)))));
        if (result.Missing.Count > 0)
        {
            AppendMissing(text, result.Missing);
        }

        return text.ToString();
    }

    private static void AppendMissing(StringBuilder text, IReadOnlyList<ListingMissing> list)
    {
        text.Append('\n').Append(Strings.Get("gui.link.listing.missing"));
        foreach (var missing in list)
        {
            text.Append("\n  ").Append(missing.Name).Append("  ")
                .Append(Strings.Get("gui.link.missing." + Camel(missing.Reason.ToString())));
        }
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

            foreach (var done in row.Pc?.Status?.Erase?.Done ?? [])
            {
                if (done.Warnings != LinkEraseWarnings.None && row.Warned.Add(done))
                {
                    SayWarnings(row, done);
                }
            }
        }

        Changed?.Invoke();
    }

    private void SayWarnings(LinkRow row, LinkErased done)
    {
        foreach (var warning in new[] { LinkEraseWarnings.StillRunning, LinkEraseWarnings.PasswordLeft, LinkEraseWarnings.ReadOnlyNotRestored })
        {
            if (done.Warnings.HasFlag(warning))
            {
                Say($"{row.Name}: {Model(done.Drive)}: {Strings.Get("gui.link.erase.warning." + Camel(warning.ToString()))}");
            }
        }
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

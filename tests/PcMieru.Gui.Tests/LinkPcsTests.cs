using System.Text.RegularExpressions;
using PcMieru.Core.Resale;
using PcMieru.Link;
using LinkState = PcMieru.Link.LinkState;

namespace PcMieru.Gui.Tests;

/// <summary>"Connect to PCs started from USB": the list and the window, against fake PCs only (nothing here opens a connection).</summary>
public class LinkPcsTests
{
    private const string Code = "00000000";
    private const string Root = @"X:\listing";

    // Only a hang guard: the hand-off itself is what is waited for.
    private static readonly TimeSpan SafetyNet = TimeSpan.FromSeconds(30);

    private sealed class FakePc(string product, LinkMode mode = LinkMode.Check) : ILinkPc
    {
        public LinkInfo Info { get; } = new("1.0", "Maker", product, [], mode);
        public LinkStatus? Status { get; set; } = Idle();
        public LinkState State { get; set; } = LinkState.Connected;
        public LinkError? Error { get; set; }
        public event Action? Changed;

        public List<string> Asked { get; } = [];
        public LinkError? Fails { get; set; }
        public TaskCompletionSource? Holds { get; set; }
        public Func<ListingResult>? Listing { get; set; }
        public byte[] Png { get; set; } = [];
        public ManualResetEventSlim Disposed { get; } = new();
        public Task DisposeTakes { get; set; } = Task.CompletedTask;

        public void Raise() => Changed?.Invoke();

        private async Task Ask(string what)
        {
            Asked.Add(what);
            if (Holds is { } holds) await holds.Task;
            if (Fails is { } error) throw new LinkException(error);
        }

        public Task StartAsync(string what) => Ask("start " + what);
        public Task CancelAsync() => Ask("cancel");

        public async Task<LinkPicture> PictureAsync()
        {
            await Ask("picture");
            return new LinkPicture("screen.png", Png);
        }

        public async Task<ListingResult> SaveListingAsync(string root)
        {
            await Ask("listing " + root);
            return Listing?.Invoke() ?? Made(root + "\\" + Info.Product);
        }

        public Func<RecordsResult>? Records { get; set; }

        public Task EraseAsync(LinkPermit permit) => Ask("erase " + permit.Id);

        public async Task<RecordsResult> SaveRecordsAsync(string folder)
        {
            await Ask("records " + folder);
            return Records?.Invoke() ?? new RecordsResult(folder + "\\records", ["pcm-erase-20260101-000000.json"], [], []);
        }

        public async ValueTask DisposeAsync()
        {
            await DisposeTakes;
            Disposed.Set();
        }
    }

    private static LinkStatus Idle(LinkJob? job = null, bool busy = false, int records = 0) => new(job, busy, records > 0, false,
        Enumerable.Range(0, records).ToDictionary(i => "r" + i, _ => LinkRecordStatus.Passed), 1);

    private static ListingResult Made(string folder, IReadOnlyList<ListingMissing>? missing = null,
        ListingCondition condition = ListingCondition.Accepted, bool text = true, bool card = true) =>
        new(folder, [], missing ?? [], text, card, condition, null, condition == ListingCondition.Rejected ? ResaleErrorCode.Shape : null);

    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _locale;
        public Queue<FakePc> Next { get; } = new();
        public List<(string Address, int Port, string Code)> Connects { get; } = [];
        public List<string> Opened { get; } = [];
        public List<string> Said { get; } = [];
        public List<Action> Posted { get; } = [];
        public int Changes { get; private set; }
        public LinkPcs Pcs { get; }

        public Rig(Language language = Language.En)
        {
            _locale = Harness.Locale(language);
            Pcs = new LinkPcs(Connect, Posted.Add, Opened.Add, Root);
            Pcs.Said += Said.Add;
            Pcs.Changed += () => Changes++;
        }

        private Task<ILinkPc> Connect(string address, int port, string code, LinkLanguage language, CancellationToken ct)
        {
            Connects.Add((address, port, code));
            return Task.FromResult<ILinkPc>(Next.Dequeue());
        }

        public async Task<FakePc> Add(string product, LinkMode mode = LinkMode.Check)
        {
            var pc = new FakePc(product, mode);
            Next.Enqueue(pc);
            Assert.True(await Pcs.ConnectAsync("192.168.0." + (Pcs.Rows.Count + 1), "5000", Code));
            return pc;
        }

        public void Deliver()
        {
            var posted = Posted.ToArray();
            Posted.Clear();
            foreach (var action in posted) action();
        }

        public void Dispose()
        {
            Pcs.Dispose();
            _locale.Dispose();
        }
    }

    [Fact]
    public async Task Several_PCs_are_listed_and_one_that_fails_leaves_the_others_alone()
    {
        using var rig = new Rig();
        var first = await rig.Add("Alpha");
        var second = await rig.Add("Beta");
        var third = await rig.Add("Gamma");
        Assert.Equal(["Maker Alpha", "Maker Beta", "Maker Gamma"], rig.Pcs.Rows.Select(r => r.Name));

        second.Fails = LinkError.Busy;
        await rig.Pcs.StartAsync(rig.Pcs.Rows);

        Assert.All(new[] { first, second, third }, pc => Assert.Equal(["start all"], pc.Asked));
        Assert.Equal(["Maker Beta: " + LinkPcs.ErrorText(LinkError.Busy)], rig.Said);
        Assert.Equal(3, rig.Pcs.Rows.Count);
    }

    [Fact]
    public async Task A_failed_connection_adds_no_row_and_says_why()
    {
        using var locale = Harness.Locale();
        var said = new List<string>();
        using var pcs = new LinkPcs((_, _, _, _, _) => throw new LinkException(LinkError.WrongCode), a => a(), _ => { }, Root);
        pcs.Said += said.Add;

        Assert.False(await pcs.ConnectAsync("192.168.0.2", "5000", Code));

        Assert.Empty(pcs.Rows);
        Assert.Equal(["192.168.0.2: " + LinkPcs.ErrorText(LinkError.WrongCode)], said);
        Assert.DoesNotContain(Code, said[0]);
    }

    [Fact]
    public async Task What_a_Japanese_input_method_types_is_accepted_and_a_port_that_is_no_number_is_refused_here()
    {
        using var rig = new Rig();
        rig.Next.Enqueue(new FakePc("Alpha"));

        Assert.True(await rig.Pcs.ConnectAsync(" １９２．１６８．０．２ ", "５０００", "0000 0000"));
        Assert.Equal(("192.168.0.2", 5000, Code), Assert.Single(rig.Connects));

        Assert.False(await rig.Pcs.ConnectAsync("192.168.0.3", "abc", Code));
        Assert.Single(rig.Connects);
        Assert.Equal(LinkPcs.ErrorText(LinkError.BadPort), rig.Said[^1]);
    }

    [Fact]
    public async Task The_state_follows_the_connection_and_a_lost_one_is_said_once()
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha");
        var row = rig.Pcs.Rows[0];
        Assert.Equal("つないでいる", rig.Pcs.StateText(row));

        pc.State = LinkState.Reconnecting;
        Assert.Equal("つなぎ直している", rig.Pcs.StateText(row));

        pc.State = LinkState.Connected;
        pc.Status = Idle(new LinkJob("all", 0.25, "2/8  メモリー\n読み書き"), busy: true);
        Assert.Equal("検査中 2/8  メモリー", rig.Pcs.StateText(row));
        pc.Status = Idle(busy: true);
        Assert.Equal("その PC の画面で操作中", rig.Pcs.StateText(row));
        pc.Status = Idle(records: 2);
        Assert.Equal("終わった", rig.Pcs.StateText(row));
        pc.Status = null;
        Assert.Equal("つないでいる", rig.Pcs.StateText(row));

        pc.State = LinkState.Closed;
        pc.Error = LinkError.Disconnected;
        pc.Raise();
        pc.Raise();
        rig.Deliver();
        Assert.Equal("切れた", rig.Pcs.StateText(row));
        Assert.Equal(["Maker Alpha: " + LinkPcs.ErrorText(LinkError.Disconnected)], rig.Said);
    }

    [Fact]
    public async Task Events_and_answers_that_arrive_after_closing_do_nothing_and_closing_does_not_wait()
    {
        using var rig = new Rig();
        var pc = await rig.Add("Alpha");
        pc.DisposeTakes = new TaskCompletionSource().Task;
        var other = await rig.Add("Beta");
        other.Holds = new TaskCompletionSource();
        other.Fails = LinkError.Disconnected;
        var asked = rig.Pcs.SaveAsync([rig.Pcs.Rows[1]], several: false);
        pc.State = LinkState.Closed;
        pc.Raise();
        var changes = rig.Changes;

        rig.Pcs.Dispose();
        other.Holds.SetResult();
        await asked;
        rig.Deliver();
        other.Raise();
        rig.Deliver();

        Assert.Empty(rig.Said);
        Assert.Empty(rig.Opened);
        Assert.Equal(changes, rig.Changes);
        Assert.True(other.Disposed.Wait(SafetyNet));
        Assert.False(await rig.Pcs.ConnectAsync("192.168.0.9", "5000", Code));
        Assert.Equal(2, rig.Connects.Count);
    }

    [Fact]
    public async Task A_PC_that_answers_after_the_window_closed_is_disconnected()
    {
        using var locale = Harness.Locale();
        var answer = new TaskCompletionSource<ILinkPc>();
        var cancelled = default(CancellationToken);
        var pcs = new LinkPcs((_, _, _, _, ct) => { cancelled = ct; return answer.Task; }, a => a(), _ => { }, Root);
        var connecting = pcs.ConnectAsync("192.168.0.2", "5000", Code);

        pcs.Dispose();
        Assert.True(cancelled.IsCancellationRequested);
        var late = new FakePc("Alpha");
        answer.SetResult(late);

        Assert.False(await connecting);
        Assert.True(late.Disposed.Wait(SafetyNet));
    }

    [Fact]
    public async Task One_listing_folder_opens_itself_and_several_open_the_folder_above_once()
    {
        using var rig = new Rig();
        await rig.Add("Alpha");
        var second = await rig.Add("Beta");
        await rig.Add("Gamma");

        await rig.Pcs.SaveAsync([rig.Pcs.Rows[0]], several: false);
        Assert.Equal([Root + "\\Alpha"], rig.Opened);

        rig.Opened.Clear();
        rig.Said.Clear();
        second.Fails = LinkError.Folder;
        await rig.Pcs.SaveAsync(rig.Pcs.Rows.ToArray(), several: true);
        Assert.Equal([Root], rig.Opened);
        Assert.Equal(3, rig.Said.Count);
        Assert.Contains("Maker Beta: " + LinkPcs.ErrorText(LinkError.Folder), rig.Said);
        Assert.All(rig.Pcs.Rows, row => Assert.False(row.Saving));
    }

    [Fact]
    public async Task What_could_not_be_fetched_is_named_with_the_reason_and_a_rejected_record_is_told()
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha");
        pc.Listing = () => Made(Root + "\\Alpha 2026",
            Enum.GetValues<ListingMissingReason>().Select(r => new ListingMissing(r + ".png", r)).ToArray(),
            ListingCondition.Rejected, text: false, card: false);

        await rig.Pcs.SaveAsync(rig.Pcs.Rows.ToArray(), several: false);

        var said = Assert.Single(rig.Said);
        Assert.Contains("出品フォルダを作りました: Alpha 2026", said);
        foreach (var reason in Enum.GetValues<ListingMissingReason>())
        {
            var key = "gui.link.missing." + char.ToLowerInvariant(reason.ToString()[0]) + reason.ToString()[1..];
            Assert.Contains(reason + ".png  " + Strings.Get(key), said);
            Assert.DoesNotContain("[" + key + "]", said);
        }

        Assert.Contains(Strings.Get("gui.link.listing.rejected"), said);
        Assert.Contains(ResaleStrings.Error(ResaleErrorCode.Shape, Language.Ja), said);
        Assert.Contains(Strings.Get("gui.link.listing.noText"), said);
        Assert.Contains(Strings.Get("gui.link.listing.noCard"), said);
    }

    [Fact]
    public void Every_failure_has_words_in_every_language_and_every_text_is_translated()
    {
        using var locale = Harness.Locale();
        foreach (var language in Strings.ProvidedLanguages)
        {
            foreach (var error in Enum.GetValues<LinkError>())
            {
                var key = "gui.link.error." + char.ToLowerInvariant(error.ToString()[0]) + error.ToString()[1..];
                Assert.Contains(LinkPcsStrings.All, e => e.Key == key);
                Assert.DoesNotContain("[" + key + "]", Strings.Get(key, language));
            }

            foreach (var entry in LinkPcsStrings.All)
            {
                var text = Strings.Get(entry.Key, language);
                if (language != Language.En) Assert.NotEqual(entry.En, text);
                Assert.DoesNotContain("SRP", text);
                Assert.DoesNotContain("TLS", text);
                Assert.Equal(Placeholders(entry.En), Placeholders(text));
            }
        }

        Assert.Equal("番号が違うか、別の PC につながっています。画面の番号を確かめてください。", Strings.Get("gui.link.error.wrongCode", Language.Ja));
    }

    private static string Placeholders(string text) => string.Join(",", Regex.Matches(text, @"\{\w+\}").Select(m => m.Value).Order(StringComparer.Ordinal));

    // The address and the number must not reach the settings, a log or a history: the files of this window have no way to write one.
    [Fact]
    public void The_window_writes_nothing_but_a_picture_the_person_saves()
    {
        var files = Directory.GetFiles(Path.Combine(Harness.GuiSource, "Pages"), "*Link*.cs");
        Assert.Equal(6, files.Length);
        foreach (var file in files)
        {
            var code = Regex.Replace(File.ReadAllText(file), @"//.*", string.Empty);
            if (Path.GetFileName(file) == "LinkPictureDialog.cs") code = code.Replace("File.WriteAllBytes(path, png);", string.Empty);
            Assert.DoesNotMatch(@"\b(GuiSettings|Context\.Settings|Registry|StreamWriter|File\.(Write|Append|Create|Open)\w*|Trace|Debug|Console|Logger|Clipboard)\b", code);
        }
    }

    private static readonly string IdA = new('a', 32);
    private static readonly string IdB = new('b', 32);
    private static readonly LinkDrive Drive = new("Contoso SSD 512", 512.1, "0000", "nvme-sanitize-block");

    private static LinkStatus Erasing(string? permit = null, LinkDrive? running = null, LinkJob? job = null,
        params LinkVerdict[] done) => new(job, running is not null, false, false, new Dictionary<string, LinkRecordStatus>(), 1,
        new LinkErase(permit is null ? null : new LinkPermit(permit, Drive, 7200), running, done.Select(v => new LinkErased(Drive, v)).ToArray()));

    [Fact]
    public async Task A_PC_started_for_erasing_is_left_out_of_checks_and_listing_folders()
    {
        using var rig = new Rig();
        var check = await rig.Add("Alpha");
        var erase = await rig.Add("Beta", LinkMode.Erase);
        erase.Status = Erasing(IdA);

        await rig.Pcs.StartAsync(rig.Pcs.Rows);
        await rig.Pcs.CancelAsync(rig.Pcs.Rows[1]);
        await rig.Pcs.SaveAsync(rig.Pcs.Rows.ToArray(), several: true);

        Assert.Equal(["start all", "listing " + Root], check.Asked);
        Assert.Empty(erase.Asked);
    }

    [Fact]
    public async Task Erasing_is_sent_only_for_the_permit_that_was_shown()
    {
        using var rig = new Rig();
        var pc = await rig.Add("Alpha", LinkMode.Erase);
        var row = rig.Pcs.Rows[0];
        var shown = new LinkPermit(IdA, Drive, 7000);

        foreach (var status in new[] { Erasing(), Erasing(IdB), null })
        {
            pc.Status = status;
            await rig.Pcs.EraseAsync(row, shown);
        }

        pc.Status = Erasing(IdA);
        pc.State = LinkState.Reconnecting;
        await rig.Pcs.EraseAsync(row, shown);
        pc.State = LinkState.Connected;
        await rig.Pcs.EraseAsync(row, shown with { Drive = Drive with { SerialLast4 = "1111" } });

        Assert.Empty(pc.Asked);
        Assert.All(rig.Said, s => Assert.Equal("Maker Alpha: " + LinkPcs.ErrorText(LinkError.NotAllowed), s));
        Assert.Equal(5, rig.Said.Count);

        rig.Said.Clear();
        await rig.Pcs.EraseAsync(row, shown);
        Assert.Equal(["erase " + IdA], pc.Asked);
        Assert.Equal(["Maker Alpha: " + Strings.Get("gui.link.erase.started")], rig.Said);
    }

    [Fact]
    public async Task No_answer_is_told_as_not_known_and_nothing_is_sent_again()
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha", LinkMode.Erase);
        pc.Status = Erasing(IdA);
        pc.Fails = LinkError.StartUnknown;

        await rig.Pcs.EraseAsync(rig.Pcs.Rows[0], new LinkPermit(IdA, Drive, 7200));

        Assert.Single(pc.Asked);
        Assert.Contains("分かりません", Assert.Single(rig.Said));
        Assert.False(rig.Pcs.Rows[0].Sending);
    }

    [Fact]
    public async Task The_erase_state_never_says_only_finished()
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha", LinkMode.Erase);
        var row = rig.Pcs.Rows[0];
        void Is(string text, LinkStatus? status)
        {
            pc.Status = status;
            Assert.Equal(text, rig.Pcs.StateText(row));
        }

        Is("許可待ち", Erasing());
        Is("始められる（Contoso SSD 512）", Erasing(IdA));
        Is("消去中", Erasing(running: Drive));
        Is("消去中（42 %）", Erasing(running: Drive, job: new LinkJob("erase", 0.42, "x")));
        Is("消去中（99 %）", Erasing(running: Drive, job: new LinkJob("erase", 1, "x")));
        Is("消去中（3 分経過）", Erasing(running: Drive, job: new LinkJob("erase", null, "3 分経過")));
        Is("終わった（Contoso SSD 512: 完了）", Erasing(done: LinkVerdict.Completed));
        Is("終わった（Contoso SSD 512: 失敗）", Erasing(done: LinkVerdict.Failed));
        Is("終わった（Contoso SSD 512: 中止）", Erasing(done: LinkVerdict.Cancelled));
        Is("終わった（Contoso SSD 512: 完了と確かめられません）", Erasing(done: LinkVerdict.Incomplete));
        Is("終わった（Contoso SSD 512: 始めませんでした）", Erasing(done: LinkVerdict.Refused));
        Is("終わった（Contoso SSD 512: 完了）。前に完了でない物: 1", Erasing(done: [LinkVerdict.Failed, LinkVerdict.Completed]));
        Is("状態が分からない", Idle());

        foreach (var entry in LinkPcsStrings.All)
        {
            Assert.DoesNotMatch("完全に消|復元できない|復元不可能|100%|NIST|DoD|証明書", entry.Ja);
            Assert.DoesNotMatch("(?i)completely erased|unrecoverable|cannot be recovered|100%|NIST|DoD|certificat", entry.En);
        }
    }

    [Fact]
    public async Task A_drive_that_may_still_be_erasing_comes_before_everything_and_is_said_once()
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha", LinkMode.Erase);
        var row = rig.Pcs.Rows[0];
        var other = Drive with { Model = "Fabrikam HDD" };
        LinkStatus With(string? permit, params LinkErased[] done) => Erasing(permit) with
        {
            Erase = new LinkErase(permit is null ? null : new LinkPermit(permit, other, 7200), null, done),
        };
        var first = new LinkErased(Drive, LinkVerdict.Failed, "2026-01-01 00:00:00", LinkEraseWarnings.StillRunning | LinkEraseWarnings.PasswordLeft);
        var plain = new LinkErased(other, LinkVerdict.Completed, "2026-01-01 01:00:00");

        pc.Status = With(IdB, first, plain);
        pc.Raise();
        rig.Deliver();
        pc.Raise();
        rig.Deliver();

        Assert.Equal("まだ消している可能性がある（Contoso SSD 512）", rig.Pcs.StateText(row));
        Assert.Equal(
            [
                "Maker Alpha: Contoso SSD 512: " + Strings.Get("gui.link.erase.warning.stillRunning"),
                "Maker Alpha: Contoso SSD 512: " + Strings.Get("gui.link.erase.warning.passwordLeft"),
            ],
            rig.Said);

        // Also without a connection: the PC must stay on.
        foreach (var state in new[] { LinkState.Reconnecting, LinkState.Closed })
        {
            pc.State = state;
            Assert.Equal("まだ消している可能性がある（Contoso SSD 512）", rig.Pcs.StateText(row));
        }

        pc.State = LinkState.Connected;
        rig.Said.Clear();
        pc.Status = With(null, first, plain, first with { At = "2026-01-01 02:00:00", Warnings = LinkEraseWarnings.ReadOnlyNotRestored });
        pc.Raise();
        rig.Deliver();
        Assert.Equal(["Maker Alpha: Contoso SSD 512: " + Strings.Get("gui.link.erase.warning.readOnlyNotRestored")], rig.Said);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(LinkError.StartUnknown, true)]
    [InlineData(LinkError.Busy, false)]
    [InlineData(LinkError.NotAllowed, false)]
    public async Task A_used_permit_is_not_offered_again_unless_it_surely_did_not_start(LinkError? error, bool used)
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha", LinkMode.Erase);
        var row = rig.Pcs.Rows[0];
        pc.Status = Erasing(IdA);
        pc.Fails = error;

        await rig.Pcs.EraseAsync(row, new LinkPermit(IdA, Drive, 7200));

        Assert.Equal(used, row.Permit is null);
        Assert.Equal(used ? "消去の開始を送った" : "始められる（Contoso SSD 512）", rig.Pcs.StateText(row));
        pc.Status = Erasing(IdB);
        Assert.Equal(IdB, row.Permit?.Id);
    }

    [Fact]
    public async Task A_folder_that_does_not_open_is_named()
    {
        using var locale = Harness.Locale(Language.Ja);
        var pcs = new LinkPcs((_, _, _, _, _) => Task.FromResult<ILinkPc>(new FakePc("Alpha")), a => a(),
            _ => throw new System.ComponentModel.Win32Exception(), Root);
        var said = new List<string>();
        pcs.Said += said.Add;
        Assert.True(await pcs.ConnectAsync("192.168.0.2", "5000", Code));

        await pcs.SaveAsync(pcs.Rows.ToArray(), several: false);

        Assert.Contains(said, s => s.EndsWith(": " + Root + "\\Alpha", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Records_that_would_overwrite_are_named()
    {
        using var rig = new Rig(Language.Ja);
        var pc = await rig.Add("Alpha", LinkMode.Erase);
        pc.Records = () => new RecordsResult(Root + "\\records", [], [],
            [new ListingMissing("pcm-erase-20260101-000000.json", ListingMissingReason.Different)]);

        await rig.Pcs.SaveRecordsAsync(rig.Pcs.Rows[0], Root);

        Assert.Equal(["records " + Root], pc.Asked);
        Assert.Contains("pcm-erase-20260101-000000.json  " + Strings.Get("gui.link.missing.different"), Assert.Single(rig.Said));
        Assert.Empty(rig.Opened);
    }

    public static TheoryData<Language> AllLanguages() => [.. Strings.ProvidedLanguages.Append(Language.Qps).Distinct()];

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void The_confirmation_keeps_doing_nothing_as_its_default_and_names_one_permit(Language language)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(language);
            using var theme = new ThemeService(ThemeMode.Light);
            var pc = new FakePc("Alpha 14 Laptop", LinkMode.Erase) { Status = Erasing() };
            var folders = new List<string>();
            using var dialog = new LinkPcsDialog(theme, (_, _, _, _, _) => Task.FromResult<ILinkPc>(pc), _ => { }, Root)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000),
                ChooseFolder = start => { folders.Add(start); return null; },
            };
            dialog.Show();
            Find<TextBox>(dialog, "linkAddress").Text = "192.168.0.2";
            Find<TextBox>(dialog, "linkPort").Text = "5000";
            Find<TextBox>(dialog, "linkCode").Text = Code;
            Find<Button>(dialog, "linkConnect").PerformClick();
            Assert.True(Ui.PumpUntil(() => dialog.Pcs.Rows.Count == 1 && dialog.Pcs.Rows[0].Pc is not null));
            var erase = Find<Button>(dialog, "linkErase");
            Assert.False(erase.Enabled);
            Assert.All(new[] { "linkStart", "linkStop", "linkListing", "linkStartAll", "linkListingAll" },
                name => Assert.False(Find<Button>(dialog, name).Enabled, name));
            Find<Button>(dialog, "linkRecords").PerformClick();
            Assert.Equal([Root], folders);

            void Change(LinkStatus status)
            {
                pc.Status = status;
                pc.Raise();
            }

            Change(Erasing(IdA));
            Assert.True(Ui.PumpUntil(() => erase.Enabled));
            Action<LinkEraseDialog> answer = confirm => { };
            var asked = 0;
            dialog.AskErase = confirm =>
            {
                asked++;
                confirm.StartPosition = FormStartPosition.Manual;
                confirm.Location = new Point(-24000, -24000);
                confirm.Show();
                answer(confirm);
                var result = confirm.DialogResult;
                confirm.Hide();
                return result;
            };

            answer = confirm =>
            {
                var no = Find<Button>(confirm, "linkEraseNo");
                Assert.Same(no, confirm.AcceptButton);
                Assert.Same(no, confirm.CancelButton);
                Assert.Same(no, confirm.ActiveControl);
                var text = string.Join("\n", Descendants(confirm).Select(c => c.Text));
                foreach (var part in new[] { "Maker Alpha 14 Laptop", "192.168.0.2", "Contoso SSD 512", UnitText.With("core.unit.size.gb", "512"), "0000", "NVMe Sanitize (Block Erase)",
                    Strings.Get("gui.link.erase.confirm.warning") })
                {
                    Assert.Contains(part, text);
                }

                Assert.Empty(SmokeText.Missing(confirm));
                Assert.Empty(SmokeTheme.Mismatches(confirm, theme.Palette));
                foreach (var size in new[] { confirm.Size, confirm.MinimumSize })
                {
                    confirm.Size = size;
                    confirm.PerformLayout();
                    var faults = SmokeRun.ResaleLayoutProblems(confirm).ToArray();
                    Assert.True(faults.Length == 0, $"{size}: {string.Join("; ", faults)}");
                    Shot(confirm, $"{language}-erase-{size.Width}x{size.Height}");
                }

                no.PerformClick();
            };
            erase.PerformClick();
            Assert.Equal(1, asked);
            Assert.Empty(pc.Asked);

            // The permit changes while the question is open: the button goes off and stays off, even if the old one comes back.
            answer = confirm =>
            {
                var ok = Find<Button>(confirm, "linkEraseOk");
                Assert.True(ok.Enabled);
                Change(Erasing(IdB));
                Assert.True(Ui.PumpUntil(() => !ok.Enabled));
                Change(Erasing(IdA));
                Application.DoEvents();
                Assert.False(ok.Enabled);
                Assert.True(Find<Control>(confirm, "linkEraseGone").Visible);
                Change(Erasing(IdB));
                confirm.DialogResult = DialogResult.OK; // and even an OK that got through sends nothing
            };
            erase.PerformClick();
            Assert.Empty(pc.Asked);

            answer = confirm => Find<Button>(confirm, "linkEraseOk").PerformClick();
            Assert.True(Ui.PumpUntil(() => erase.Enabled));
            erase.PerformClick();
            Assert.Equal(["erase " + IdB], pc.Asked);

            foreach (var size in new[] { dialog.Size, dialog.MinimumSize })
            {
                dialog.Size = size;
                dialog.PerformLayout();
                var faults = SmokeRun.ResaleLayoutProblems(dialog).ToArray();
                Assert.True(faults.Length == 0, $"{size}: {string.Join("; ", faults)}");
                Shot(dialog, $"{language}-eraserow-{size.Width}x{size.Height}");
            }
        });
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void The_window_fits_its_smallest_and_first_size(Language language)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(language);
            using var theme = new ThemeService(ThemeMode.Light);
            var pcs = new Queue<FakePc>();
            var first = new FakePc("Alpha 14 Laptop") { Status = Idle(new LinkJob("all", 0.25, "2/8  Memory\nwriting"), busy: true) };
            pcs.Enqueue(first);
            pcs.Enqueue(new FakePc("Beta Tower") { Status = Idle(records: 8) });
            using var dialog = new LinkPcsDialog(theme, (_, _, _, _, _) => Task.FromResult<ILinkPc>(pcs.Dequeue()), _ => { }, Root)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000),
            };
            dialog.Show();
            var start = Find<Button>(dialog, "linkStart");
            Assert.False(start.Enabled);
            foreach (var n in new[] { 2, 3 })
            {
                Find<TextBox>(dialog, "linkAddress").Text = "192.168.0." + n;
                Find<TextBox>(dialog, "linkPort").Text = "5000";
                Find<TextBox>(dialog, "linkCode").Text = Code;
                Find<Button>(dialog, "linkConnect").PerformClick();
            }

            Assert.True(Ui.PumpUntil(() => dialog.Pcs.Rows.Count == 2 && dialog.Pcs.Rows.All(r => r.Pc is not null)));
            Assert.All(new[] { "linkAddress", "linkPort", "linkCode" }, name => Assert.Equal(string.Empty, Find<TextBox>(dialog, name).Text));
            Assert.True(start.Enabled);
            start.PerformClick();
            Assert.Equal(["start all"], first.Asked);
            Find<Button>(dialog, "linkListingAll").PerformClick();
            Assert.True(Ui.PumpUntil(() => Find<TextBox>(dialog, "linkMessages").Lines.Length >= 2));

            Assert.Empty(SmokeText.Missing(dialog));
            Assert.Empty(SmokeTheme.Mismatches(dialog, theme.Palette));
            Assert.All(Descendants(dialog).Where(c => c is TextBox or GridView), c => Assert.False(string.IsNullOrEmpty(c.AccessibleName), c.Name));
            foreach (var size in new[] { dialog.Size, dialog.MinimumSize })
            {
                dialog.Size = size;
                dialog.PerformLayout();
                var faults = SmokeRun.ResaleLayoutProblems(dialog).ToArray();
                Assert.True(faults.Length == 0, $"{size}: {string.Join("; ", faults)}");
                Shot(dialog, $"{language}-{size.Width}x{size.Height}");
            }

            // An event from a pool thread while the window is open reaches the window; one after closing does nothing.
            first.State = LinkState.Closed;
            first.Error = LinkError.Disconnected;
            Task.Run(first.Raise).Wait();
            Assert.True(Ui.PumpUntil(() => Find<TextBox>(dialog, "linkMessages").Text.Contains(LinkPcs.ErrorText(LinkError.Disconnected))));
            dialog.Close();
            Task.Run(first.Raise).Wait();
            Assert.True(first.Disposed.Wait(SafetyNet));
            Assert.Empty(dialog.Pcs.Rows);
        });
    }

    [Theory]
    [InlineData(Language.Ja)]
    [InlineData(Language.En)]
    public void The_picture_window_fits_and_bytes_that_are_no_screen_are_not_shown(Language language)
    {
        Ui.Run(_ =>
        {
            using var locale = Harness.Locale(language);
            using var theme = new ThemeService(ThemeMode.Light);
            using var source = new Bitmap(320, 200);
            using (var g = Graphics.FromImage(source)) g.Clear(Color.SteelBlue);
            using var stream = new MemoryStream();
            source.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            var png = stream.ToArray();
            var huge = (byte[])png.Clone();
            huge[16] = huge[20] = 0x7F;

            Assert.Null(LinkPictureDialog.Decode([1, 2, 3]));
            Assert.Null(LinkPictureDialog.Decode(huge));
            Assert.Null(LinkPictureDialog.Decode(png[..30]));
            using var dialog = new LinkPictureDialog(theme, "Maker Alpha", "screen.png", png, LinkPictureDialog.Decode(png)!)
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-24000, -24000),
            };
            dialog.Show();
            Assert.Empty(SmokeText.Missing(dialog));
            Assert.Empty(SmokeTheme.Mismatches(dialog, theme.Palette));
            foreach (var size in new[] { dialog.Size, dialog.MinimumSize })
            {
                dialog.Size = size;
                dialog.PerformLayout();
                Assert.Empty(SmokeRun.ResaleLayoutProblems(dialog));
                Shot(dialog, $"{language}-picture-{size.Width}x{size.Height}");
            }
        });
    }

    private static T Find<T>(Control root, string name) where T : Control => Assert.IsAssignableFrom<T>(Assert.Single(root.Controls.Find(name, true)));

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));

    private static void Shot(Form form, string name)
    {
        if (Environment.GetEnvironmentVariable("PCM_LINK_SHOTS") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(directory, name + ".png"));
    }
}

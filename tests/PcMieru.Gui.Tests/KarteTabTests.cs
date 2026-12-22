using PcMieru.Checks;
using PcMieru.Core.Karte;
using PcMieru.TestSupport;

namespace PcMieru.Gui.Tests;

/// <summary>
/// The 「カルテ」 tab and what makes its records (docs/SPEC-RESALE.md §9): the once-a-day setting is off until it is turned on, nothing is deleted
/// without a question that names it, and every number and header can be read. The records are made up and kept in memory.
/// </summary>
public class KarteTabTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 3, 0, 0, DateTimeKind.Utc);

    // ---- the once-a-day record ----

    [Fact]
    public void The_daily_record_is_off_until_it_is_turned_on()
    {
        Ui.Run(ui =>
        {
            var rig = new HubRig();
            Assert.False(rig.Hub.Daily);

            Finish(ui, rig.Hub.RunDailyAsync(NoWait));

            Assert.Equal(0, rig.Measured);
            Assert.Empty(rig.Records);
            Assert.Null(rig.Settings.GetValue(KarteHub.LastDailyKey));
        });
    }

    [Fact]
    public void The_daily_record_waits_and_is_made_once_a_day()
    {
        Ui.Run(ui =>
        {
            var rig = new HubRig();
            rig.Hub.Daily = true;
            TimeSpan? waited = null;
            var go = new TaskCompletionSource();
            var run = rig.Hub.RunDailyAsync((delay, _) =>
            {
                waited = delay;
                return go.Task;
            });
            ui.Pump();
            Assert.Equal((KarteHub.DailyDelay, 0), (waited, rig.Measured));

            go.SetResult();
            Finish(ui, run);
            Assert.Equal((1, 1), (rig.Measured, rig.Records.Count));
            Assert.True(rig.Hub.Last is { Automatic: true, Record: not null, Failure: null });

            // Again on the same day: nothing. On the next day: one more.
            Finish(ui, rig.Hub.RunDailyAsync(NoWait));
            Assert.Equal(1, rig.Measured);
            rig.Time = Now.AddDays(1);
            Finish(ui, rig.Hub.RunDailyAsync(NoWait));
            Assert.Equal((2, 2), (rig.Measured, rig.Records.Count));
        });
    }

    [Fact]
    public void Turning_the_setting_off_or_closing_while_it_waits_makes_no_record()
    {
        Ui.Run(ui =>
        {
            var off = new HubRig();
            off.Hub.Daily = true;
            Finish(ui, off.Hub.RunDailyAsync((_, _) =>
            {
                off.Hub.Daily = false;
                return Task.CompletedTask;
            }));

            var closed = new HubRig();
            closed.Hub.Daily = true;
            var run = closed.Hub.RunDailyAsync(Task.Delay);
            closed.Hub.Dispose();
            Finish(ui, run);

            Assert.Equal((0, 0), (off.Measured, closed.Measured));
        });
    }

    [Fact]
    public void A_record_made_by_hand_today_stands_for_the_daily_one()
    {
        Ui.Run(ui =>
        {
            var rig = new HubRig();
            rig.Hub.Daily = true;
            Finish(ui, rig.Hub.RecordAsync());
            Finish(ui, rig.Hub.RunDailyAsync(NoWait));
            Assert.Equal((1, 1), (rig.Measured, rig.Records.Count));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_day_recorded_by_hand_gets_no_daily_record_after_that_one_was_deleted(bool dailyWasOn)
    {
        Ui.Run(ui =>
        {
            var rig = new HubRig();
            rig.Hub.Daily = dailyWasOn;
            Finish(ui, rig.Hub.RecordAsync());
            var made = Assert.Single(rig.Records);
            Assert.NotNull(rig.Settings.GetValue(KarteHub.LastDailyKey));
            Finish(ui, rig.Hub.Store.DeleteAsync(made));

            rig.Hub.Daily = true;
            Finish(ui, rig.Hub.RunDailyAsync(NoWait));
            Assert.Empty(rig.Records);
            rig.Time = Now.AddDays(1);
            Finish(ui, rig.Hub.RunDailyAsync(NoWait));
            Assert.Single(rig.Records);
        });
    }

    [Fact]
    public void A_failed_measurement_is_told_and_leaves_no_record()
    {
        Ui.Run(ui =>
        {
            var rig = new HubRig { Failure = new IOException("made up") };
            Finish(ui, rig.Hub.RecordAsync());
            Assert.Equal(KarteDaily.MeasureFailed, rig.Hub.Last?.Failure);
            Assert.False(rig.Hub.Busy);
            Assert.Empty(rig.Records);
            Assert.Null(rig.Settings.GetValue(KarteHub.LastDailyKey)); // no record, so the day is still open
        });
    }

    [Fact]
    public void Sample_data_is_never_recorded()
    {
        Ui.Run(ui =>
        {
            var rig = new HubRig(sample: true);
            rig.Hub.Daily = true;
            Finish(ui, rig.Hub.RecordAsync());
            Finish(ui, rig.Hub.RunDailyAsync(NoWait));
            Assert.Equal(0, rig.Measured);
        });
    }

    [Fact]
    public void The_sample_records_are_records_the_reader_accepts()
    {
        foreach (var record in InMemoryKarteStore.Sample)
        {
            Assert.Equal(record.Id, KarteImporter.Import(KarteImporter.Export(record), Now).Id);
        }
    }

    // ---- the tab ----

    [Fact]
    public void With_no_record_and_with_one_the_tab_says_so_and_draws_no_change()
    {
        Ui.Run(ui =>
        {
            using var none = new TabRig([]);
            none.Load(ui);
            Assert.Equal(0, none.Tab.Months.VirtualListSize);
            Assert.Contains(KarteText.Notes(KarteTable.Build([]), Language.En)[0], none.Tab.NotesText, StringComparison.Ordinal);
            Assert.False(none.Tab.DeleteAllButton.Enabled);
            Assert.False(none.Tab.DailyBox.Checked);
            Assert.Contains(KarteText.FansNotRead(Language.En), none.Tab.NotesText, StringComparison.Ordinal);

            using var one = new TabRig([Record(9, 1000, 100)]);
            one.Load(ui);
            Assert.NotEqual(0, one.Tab.Months.VirtualListSize);
            Assert.Contains(KarteText.Notes(KarteTable.Build([Record(9, 1000, 100)]), Language.En)[0], one.Tab.NotesText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void One_record_is_deleted_only_after_a_question_that_names_it()
    {
        Ui.Run(ui =>
        {
            var (older, newer) = (Record(9, 1000, 100), Record(10, 1100, 120));
            using var rig = new TabRig([older, newer]);
            rig.Load(ui);
            Assert.False(rig.Tab.DeleteButton.Visible);
            rig.Tab.ShowRecords(true);
            Assert.False(rig.Tab.DeleteButton.Enabled);

            // Nothing is chosen: no question, nothing deleted.
            Finish(ui, rig.Tab.DeleteSelectedAsync());
            Assert.Empty(rig.Asked);

            rig.Tab.Records.SelectedIndices.Add(1);
            rig.Tab.RefreshState();
            Assert.True(rig.Tab.DeleteButton.Enabled);
            rig.Answer = false;
            Finish(ui, rig.Tab.DeleteSelectedAsync());
            Assert.Contains(KarteText.Time(older), Assert.Single(rig.Asked), StringComparison.Ordinal);
            Assert.Equal(2, rig.Tab.Records.VirtualListSize);

            rig.Answer = true;
            Finish(ui, rig.Tab.DeleteSelectedAsync());
            Assert.Equal(1, rig.Tab.Records.VirtualListSize);
            Assert.Equal(newer.Id, Assert.Single(rig.Left()).Id);
        });
    }

    [Fact]
    public void All_records_are_deleted_only_after_a_question_that_says_how_many()
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([Record(9, 1000, 100), Record(10, 1100, 120), Record(11, 1200, 140)]);
            rig.Load(ui);
            Finish(ui, rig.Tab.DeleteAllAsync());
            Assert.Contains("(3 ", Assert.Single(rig.Asked), StringComparison.Ordinal);
            Assert.Equal(3, rig.Left().Count);

            rig.Answer = true;
            Finish(ui, rig.Tab.DeleteAllAsync());
            Assert.Empty(rig.Left());
            Assert.Equal(0, rig.Tab.Months.VirtualListSize);
            Assert.Contains("Deleted: 3", rig.Tab.NoticeText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Nothing_is_deleted_when_a_record_began_while_the_question_was_on_the_screen()
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([Record(9, 1000, 100), Record(10, 1100, 120)]);
            rig.Load(ui);
            var gate = new TaskCompletionSource();
            rig.Hub.Gate = gate.Task;
            Task? recording = null;
            rig.Tab.Confirm = (_, _, _) =>
            {
                recording = rig.Hub.Hub.RecordAsync();
                return true;
            };

            Finish(ui, rig.Tab.DeleteAllAsync());
            Assert.True(rig.Hub.Hub.Busy);
            Assert.Equal(2, rig.Left().Count);

            gate.SetResult();
            Finish(ui, recording!);
            Assert.Equal(3, rig.Left().Count);
        });
    }

    [Fact]
    public void The_button_records_once_and_the_table_is_read_again()
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([]);
            rig.Load(ui);
            Finish(ui, rig.Tab.RecordAsync());
            Assert.True(ui.Until(() => rig.Tab.IsReady && rig.Tab.Records.VirtualListSize == 1));
            Assert.Contains(KarteText.Saved(Assert.Single(rig.Left()), Language.En), rig.Tab.NoticeText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_box_turns_the_setting_on_and_records_nothing_by_itself()
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([]);
            rig.Load(ui);
            rig.Tab.DailyBox.Checked = true;
            ui.Pump();
            Assert.True(rig.Hub.Hub.Daily);
            Assert.Equal(0, rig.Hub.Measured);
        });
    }

    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Ja)]
    [InlineData(Language.De)]
    [InlineData(Language.Ru)]
    [InlineData(Language.ZhHant)]
    public void Every_header_and_every_value_fits_its_column_and_no_control_leaves_the_bar(Language language)
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([.. InMemoryKarteStore.Sample], language, new Size(560, 380));
            rig.Load(ui);
            var grid = rig.Tab.Months;
            Assert.NotEqual(0, grid.VirtualListSize);
            for (var column = 0; column < grid.Columns.Count; column++)
            {
                Assert.True(grid.Columns[column].Width >= grid.HeaderNeed(column), $"{language}: the header \"{grid.Columns[column].Text}\" is cut");
                for (var row = 0; row < grid.VirtualListSize; row++)
                {
                    Assert.False(grid.IsCut(row, column), $"{language}: \"{grid.Cells!(row, column).Text}\" is cut in column {column}");
                }
            }

            rig.Tab.ShowRecords(true);
            var bar = Assert.Single(rig.Tab.Controls.Find("karteBar", false));
            Assert.All(bar.Controls.Cast<Control>().Where(c => c.Visible), c =>
                Assert.True(bar.ClientRectangle.Contains(c.Bounds), $"{language}: {c.Name} {c.Bounds} leaves {bar.ClientRectangle}"));
        });
    }

    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Ja)]
    [InlineData(Language.De)]
    [InlineData(Language.Ru)]
    public void In_a_small_window_the_table_keeps_some_rows_and_the_tab_scrolls_to_its_end(Language language)
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([.. InMemoryKarteStore.Sample], language, new Size(520, 260));
            rig.Load(ui);
            var tab = rig.Tab;
            var footer = Assert.Single(tab.Controls.Find("karteFooter", false));
            Assert.True(tab.VerticalScroll.Visible, $"{language}: no way to reach what does not fit");
            Assert.InRange(tab.Months.Height, 130, 140);
            Assert.Equal(tab.DisplayRectangle.Bottom, footer.Bottom);

            // Made larger, there is room for all of it: no scroll bar, and the table takes the rest.
            tab.FindForm()!.ClientSize = new Size(1000, 700);
            ui.Pump();
            Assert.False(tab.VerticalScroll.Visible, $"{language}: a scroll bar with nothing to scroll to");
            Assert.True(tab.Months.Height > 300, $"{language}: the table is {tab.Months.Height} high");
            Assert.Equal(tab.ClientSize.Height, footer.Bottom);

            tab.FindForm()!.ClientSize = new Size(520, 260);
            ui.Pump();
            Assert.True(tab.VerticalScroll.Visible);
            Assert.InRange(tab.Months.Height, 130, 140);
        });
    }

    [Fact]
    public void A_very_long_part_name_does_not_push_the_numbers_away()
    {
        Ui.Run(ui =>
        {
            using var rig = new TabRig([KarteSamples.Record(new(2026, 9, 15, 3, 0, 0, TimeSpan.Zero), KarteSamples.Drive(new string('W', 60), 1000, 100))], Language.En, new Size(560, 380));
            rig.Load(ui);
            Assert.Equal(320, rig.Tab.Months.Columns[1].Width);
        });
    }

    // ---- what the tests are made of ----

    private static Task NoWait(TimeSpan delay, CancellationToken ct) => Task.CompletedTask;

    private static void Finish(QueueContext ui, Task task)
    {
        Assert.True(ui.Until(() => task.IsCompleted));
        task.GetAwaiter().GetResult();
    }

    private static KarteDocument Record(int month, long hours, long gigabytes) =>
        KarteSamples.Record(new(2026, month, 15, 3, 0, 0, TimeSpan.Zero), KarteSamples.Drive("Sample SSD 1TB", hours, gigabytes));

    private sealed class HubRig
    {
        private readonly InMemoryKarteStore _store;
        private int _measured;

        public HubRig(bool sample = false, IEnumerable<KarteDocument>? records = null)
        {
            _store = new InMemoryKarteStore(records);
            Hub = new KarteHub(_store, Settings, async (_, _) =>
            {
                Interlocked.Increment(ref _measured);
                await Gate;
                return Failure is { } failure ? throw failure : KarteSamples.Record(new(Time), KarteSamples.Drive("Sample SSD 1TB", 1000));
            }, sample, () => Time);
        }

        public GuiSettings Settings { get; } = new();

        public KarteHub Hub { get; }

        public DateTime Time { get; set; } = Now;

        public Exception? Failure { get; init; }

        /// <summary>A measurement ends when this has.</summary>
        public Task Gate { get; set; } = Task.CompletedTask;

        public int Measured => Volatile.Read(ref _measured);

        public IReadOnlyList<KarteDocument> Records => _store.ListAsync(false, CancellationToken.None).GetAwaiter().GetResult().Records;
    }

    private sealed class TabRig : IDisposable
    {
        private readonly IDisposable _locale;
        private readonly ThemeService _theme = new(ThemeMode.Light);
        private readonly PcMieruServices _services;
        private readonly SnapshotPump _pump;
        private readonly Form _host;

        public TabRig(KarteDocument[] records, Language language = Language.En, Size? size = null)
        {
            _locale = Harness.Locale(language);
            _services = PcMieruServices.Create(new PcMieruOptions { ForceFakes = true });
            _pump = new SnapshotPump(_services);
            Hub = new HubRig(records: records);
            Context = new GuiContext(_services, _pump, _theme, Hub.Settings) { Karte = Hub.Hub };
            Tab = new KarteTab(Context, static v => v)
            {
                Dock = DockStyle.Fill,
                Confirm = (_, message, _) =>
                {
                    Asked.Add(message);
                    return Answer;
                },
            };

            // Shown far outside every screen: a selection and "is it visible" need a window that is shown.
            _host = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new(-24000, -24000), ClientSize = size ?? new(900, 500) };
            _host.Controls.Add(Tab);
            _host.Show();
        }

        public HubRig Hub { get; }

        public GuiContext Context { get; }

        public KarteTab Tab { get; }

        public List<string> Asked { get; } = [];

        public bool Answer { get; set; }

        public IReadOnlyList<KarteDocument> Left() => Hub.Records;

        public void Load(QueueContext ui)
        {
            Tab.OnShown();
            Finish(ui, Tab.LoadTask);
            Assert.True(Tab.IsReady);
        }

        public void Dispose()
        {
            _host.Dispose();
            Context.ExistingChecks?.Dispose();
            _pump.Dispose();
            _services.Dispose();
            _theme.Dispose();
            _locale.Dispose();
        }
    }
}

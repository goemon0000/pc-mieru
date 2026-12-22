using System.Text;
using PcMieru.Checks;
using PcMieru.Core;
using PcMieru.Core.Karte;

namespace PcMieru.Cli.Commands;

/// <summary>
/// <c>pcmi karte</c> (docs/SPEC-RESALE.md section 9): the monthly table of the records kept on this PC. It writes nothing, not even a corrupt
/// file's new name. With <c>--record</c> it takes one measurement and keeps it.
/// </summary>
public sealed class KarteCommand : ICliCommand
{
    public string Name => "karte";
    public string Usage => "pcmi karte [--record]";
    public IReadOnlyList<OptionSpec> Options { get; } = [new("record")];

    public IReadOnlyList<StringEntry> Texts { get; } =
    [
        new("cli.help.karte", "この PC の SSD・温度・GPU ファンの月ごとの記録を表示", "Show the monthly records of the drives, temperatures and GPU fan of this PC")
    ];

    public async Task<ExitCode> RunAsync(CliContext context, ParsedArgs args)
    {
        args.RequirePositionals(0, 0);
        var store = new KarteStore(context.KarteFolder);
        return args.Has("record")
            ? await RecordAsync(context, store).ConfigureAwait(false)
            : await ShowAsync(context, store).ConfigureAwait(false);
    }

    private static async Task<ExitCode> RecordAsync(CliContext context, KarteStore store)
    {
        var services = context.Services();
        if (services.UsesFakeData)
        {
            context.Err.WriteLine(KarteText.SampleRefused(context.Language));
            return ExitCode.Failure;
        }

        KarteDocument record;
        try
        {
            record = await KarteRecorder.MeasureAsync(services, VersionCommand.CurrentVersion, automatic: false, context.Ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            context.Err.WriteLine(KarteText.NotSaved(KarteDaily.MeasureFailed, context.Language));
            return ExitCode.Failure;
        }

        return await SaveAsync(context, store, record).ConfigureAwait(false);
    }

    internal static async Task<ExitCode> SaveAsync(CliContext context, IKarteStore store, KarteDocument record)
    {
        using var hold = CliShutdown.Hold();
        var saved = await store.SaveAsync(record).ConfigureAwait(false);
        if (saved.Status != CheckSaveStatus.Saved)
        {
            context.Err.WriteLine(KarteText.NotSaved(saved.FailureCode, context.Language));
            return ExitCode.Failure;
        }

        context.Out.WriteLine(KarteText.Saved(record, context.Language));
        return ExitCode.Success;
    }

    private static async Task<ExitCode> ShowAsync(CliContext context, KarteStore store)
    {
        KarteListing listing;
        try
        {
            listing = await store.ListAsync(moveCorruptAside: false, context.Ct).ConfigureAwait(false);
        }
        catch (CheckHistoryFolderException ex)
        {
            context.Err.WriteLine(KarteText.FolderFailed(context.Language) + " [" + CliText.Printable(ex.Message) + "]");
            return ExitCode.Failure;
        }

        foreach (var warning in listing.Warnings)
        {
            context.Err.WriteLine(KarteText.Warning(warning.Code, warning.Count, context.Language));
        }

        if (listing.NotRead > 0)
        {
            context.Err.WriteLine(KarteText.NotRead(listing.NotRead, context.Language));
        }

        context.Out.Write(Render(KarteTable.Build(listing.Records), context.Language));
        return ExitCode.Success;
    }

    /// <summary>One table per part, with the columns that part can have.</summary>
    internal static string Render(KarteTable table, Language language)
    {
        var text = new StringBuilder();
        var headers = KarteText.Headers(language);
        foreach (var line in table.Lines)
        {
            // The columns of KarteCells: 0 the month, 1 the part (the heading here), 2-7 the drive's, 8 the temperature, 9 the GPU fan.
            int[] columns = line.IsGpu ? [0, 8, 9] : [0, 2, 3, 4, 5, 6, 7, 8];
            text.Append(CliText.Printable(KarteText.Part(line, language))).Append('\n');
            text.Append(CliTable.Render([.. columns.Select(c => headers[c])], [.. line.Rows.Select(row =>
            {
                var cells = KarteText.Cells(line, row, language).ToArray();
                // The words of a month without values stand in the third cell, which a GPU does not show.
                return row.Kind == KarteRowKind.Values ? columns.Select(c => cells[c]).ToArray()
                    : [cells[0], cells[2], .. Enumerable.Repeat("", columns.Length - 2)];
            })]));
            text.Append('\n');
        }

        foreach (var note in (string[])[.. KarteText.Drops(table, language), .. KarteText.Notes(table, language), KarteText.FansNotRead(language)])
        {
            text.Append(CliText.Printable(note)).Append('\n');
        }

        return text.ToString();
    }
}

using System.Text;
using PcMieru.Checks;
using PcMieru.Core;
using PcMieru.Core.Hardware.Model;
using PcMieru.Core.Resale;

namespace PcMieru.Cli.Commands;

public sealed class ResaleCommand : ICliCommand
{
    public string Name => "resale";
    public string Usage => "pcmi resale [--from <condition.json>] [--notes <listing.json>] [--short] [--json] [-o <file>] [--force]";

    public IReadOnlyList<OptionSpec> Options { get; } =
    [
        new("from", TakesValue: true), new("notes", TakesValue: true), new("short"), new("json"),
        new("output", 'o', TakesValue: true), new("force")
    ];

    public IReadOnlyList<StringEntry> Texts { get; } =
    [
        new("cli.help.resale", "中古販売用の説明文・計測結果を出力", "Export a resale description or measurements")
    ];

    public async Task<ExitCode> RunAsync(CliContext context, ParsedArgs args)
    {
        args.RequirePositionals(0, 0);
        ResaleStrings.Register();
        try
        {
            var notes = args.Get("notes") is { } notesPath
                ? ConditionImporter.ImportListing(await ConditionImporter.ReadFileAsync(notesPath, context.Ct).ConfigureAwait(false))
                : null;
            var output = args.Get("output");
            if (output is not null && File.Exists(output) && !args.Has("force"))
            {
                context.Err.WriteLine(context.Text("report.resale.exists"));
                return ExitCode.Failure;
            }

            ConditionDocument document;
            var historyUnread = false;
            if (args.Get("from") is { } path)
            {
                document = ConditionImporter.Import(await ConditionImporter.ReadFileAsync(path, context.Ct).ConfigureAwait(false));
            }
            else
            {
                var services = context.Services();
                var hardware = await services.Hardware.GetAsync(HardwareCategory.All, context.Ct).ConfigureAwait(false);
                var health = await services.StorageHealth.ReadAsync(false, context.Ct).ConfigureAwait(false);
                var checks = await ConditionHistory.ReadAsync(context.OpenHistory(), context.Ct).ConfigureAwait(false);
                historyUnread = checks.Unread;
                if (historyUnread)
                {
                    context.Err.WriteLine(context.Text("report.resale.historyUnread"));
                }

                document = ConditionBuilder.Build(hardware, health, checks.Checks, VersionCommand.CurrentVersion);
            }

            byte[] bytes;
            if (args.Has("json"))
            {
                bytes = ConditionImporter.Export(document);
            }
            else
            {
                var rendered = ConditionRenderer.Render(document, notes, context.Language, args.Has("short"), historyUnread: historyUnread);
                if (rendered.Truncated)
                {
                    context.Err.WriteLine(context.Text("report.resale.truncated"));
                }

                if (rendered.NotesMayIdentifyPerson)
                {
                    context.Err.WriteLine(context.Text("report.resale.notesPrivacy"));
                }

                bytes = Encoding.UTF8.GetBytes(rendered.Text);
            }

            if (output is null)
            {
                context.Out.WriteLine(Encoding.UTF8.GetString(bytes));
            }
            else
            {
                await using var stream = new FileStream(output, args.Has("force") ? FileMode.Create : FileMode.CreateNew, FileAccess.Write);
                await stream.WriteAsync(bytes, context.Ct).ConfigureAwait(false);
            }

            return ExitCode.Success;
        }
        catch (ResaleImportException ex)
        {
            context.Err.WriteLine(ex.Code + ": " + ex.Reason(context.Language));
            return ExitCode.Failure;
        }
    }
}

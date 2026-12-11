using PcMieru.Checks.SystemInfo;
using PcMieru.Cli.Mcp;
using PcMieru.Core;

namespace PcMieru.Cli.Commands;

public sealed class McpCommand : ICliCommand
{
    public string Name => "mcp";

    public string Usage => "pcmi mcp [--no-redact]";

    public IReadOnlyList<OptionSpec> Options { get; } = [new("no-redact")];

    public IReadOnlyList<StringEntry> Texts { get; } =
    [
        new("cli.help.mcp", "MCP サーバ（stdio・読み取り専用）。--no-redact は起動時だけの指定", "MCP server over stdio (read-only). --no-redact can only be given at start-up"),
    ];

    public async Task<ExitCode> RunAsync(CliContext context, ParsedArgs args)
    {
        args.RequirePositionals(0, 0);
        var services = context.Services(redact: !args.Has("no-redact"));
        // The administrator guidance tool is fixed MCP data and needs no system reader.
        var server = new McpServer(services.Insights, services.Redactor, VersionCommand.CurrentVersion,
            context.OpenHistory(), context.OpenPartyView(), services.OpenHardwareDetails(), services.OpenDisplayProtection(),
            context.OpenHardwareHistory(services), WindowsDiagnostics.OpenCrashTimeline(), WindowsDiagnostics.OpenReliability(),
            WindowsDiagnostics.OpenFailures(), WindowsDiagnostics.OpenBootDurations(), WindowsDiagnostics.OpenStartup(),
            WindowsDiagnostics.OpenDefender());
        await server.RunAsync(context.In, context.Out, context.Ct).ConfigureAwait(false);
        return ExitCode.Success;
    }
}

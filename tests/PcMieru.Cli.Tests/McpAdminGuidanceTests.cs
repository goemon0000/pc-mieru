using System.Text.Json.Nodes;
using PcMieru.Cli.Mcp;
using PcMieru.Core.Reporting;

namespace PcMieru.Cli.Tests;

public class McpAdminGuidanceTests
{
    private const string Tool = "get_windows_admin_guidance";
    private static readonly (string Id, string Category, string Command, string Effect, string Ja, string En)[] Expected =
    [
        ("security_recent", "securityLog", "wevtutil qe Security /rd:true /c:20 /f:text", "readsLog",
            "直近20件を手元で表示。共有前に個人情報を確認。",
            "Shows the last 20 entries locally. Review personal information before sharing."),
        ("sfc_verify", "systemFiles", "sfc /verifyonly", "checksIntegrity",
            "整合性の検査。修復は行わない。", "Checks integrity without repairing files."),
        ("sfc_repair", "systemFiles", "sfc /scannow", "mayRepair",
            "必要性を判断した場合の修復。保護システムファイルを変更し得る。",
            "Use when repair is warranted. May change protected system files."),
        ("dism_scan", "componentStore", "DISM /Online /Cleanup-Image /ScanHealth", "checksIntegrity",
            "コンポーネントストアを検査。時間がかかる場合がある。",
            "Scans the component store. This can take time."),
        ("dism_repair", "componentStore", "DISM /Online /Cleanup-Image /RestoreHealth", "mayRepair",
            "必要性を判断した場合の修復。システムを変更し、更新元と通信する場合がある。",
            "Use when repair is warranted. May change the system and contact an update source."),
        ("energy_report", "energy", "powercfg /energy /duration 60 /output \"%TEMP%\\pcmieru-energy.html\"", "writesReport",
            "PC がアイドルのときに実行すると HTML を作る。",
            "Writes an HTML report. Run while the PC is idle."),
        ("boot_log_recent", "bootLog",
            """wevtutil qe Microsoft-Windows-Diagnostics-Performance/Operational /q:"*[System[(EventID=100 or EventID=200)]]" /rd:true /c:20 /f:text""",
            "readsLog", "起動・終了の記録が閲覧できない場合の確認。",
            "Checks boot and shutdown records when they are inaccessible."),
    ];

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"category":"all","language":"en"}""", false)]
    public async Task The_fixed_proposals_and_instructions_match_the_spec_in_order(string arguments, bool japanese)
    {
        using var services = McpRun.Services();
        // A local name that coincides with fixed command or instruction text must leave it intact.
        var redactor = new SimpleRedactor(new("Administrator", "Security", @"C:\Users\Administrator"), true);
        var messages = await McpRun.RunWithHistoryAsync(McpRun.EmptyHistory(), redactor, services.Insights, services.Redactor,
            McpRun.Initialize, McpRun.Call("guidance", Tool, arguments));
        var result = McpRun.Reply(messages, "guidance")["result"]!;
        Assert.False((bool)result["isError"]!);
        var data = result["structuredContent"]!;
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse((string)result["content"]![0]!["text"]!)));
        Assert.Equal("pcm-win-admin-guidance/1", (string?)data["format"]);
        Assert.EndsWith("Z", (string?)data["takenAtUtc"]);
        Assert.True(DateTimeOffset.TryParse((string?)data["takenAtUtc"], out var timestamp));
        Assert.Equal(TimeSpan.Zero, timestamp.Offset);
        Assert.True((bool)data["redacted"]!);
        Assert.False((bool)data["truncated"]!);
        Assert.Null(data["window"]);
        Assert.Empty(data["coverage"]!.AsArray());
        Assert.Empty(data["warnings"]!.AsArray());
        var proposals = data["proposals"]!;
        Assert.Equal("ok", (string?)proposals["status"]);
        Assert.Equal("staticGuidance", (string?)proposals["source"]);
        Assert.Collection(proposals["value"]!.AsArray(), Expected.Select(expected => (Action<JsonNode?>)(row =>
        {
            Assert.Equal(7, row!.AsObject().Count);
            Assert.Equal(expected.Id, (string?)row["id"]);
            Assert.Equal(expected.Category, (string?)row["category"]);
            Assert.Equal("manualCommand", (string?)row["kind"]);
            Assert.True((bool)row["requiresAdministrator"]!);
            Assert.Equal(expected.Command, (string?)row["command"]);
            Assert.Equal(expected.Effect, (string?)row["effect"]);
            var expectedInstruction = (expected.Id == "energy_report", japanese) switch
            {
                (true, true) => "必要な場合は、管理者として開いたコマンド プロンプト（cmd）でご自身で実行してください。" + expected.Ja,
                (true, false) => "If needed, run this yourself in Command Prompt (cmd) opened as administrator. " + expected.En,
                (false, true) => "必要な場合は、管理者として開いたターミナルでご自身で実行してください。" + expected.Ja,
                (false, false) => "If needed, run this yourself in a terminal opened as administrator. " + expected.En,
            };
            Assert.Equal(expectedInstruction, (string?)row["instruction"]);
        })).ToArray());
    }

    [Theory]
    [InlineData("securityLog")]
    [InlineData("systemFiles")]
    [InlineData("componentStore")]
    [InlineData("energy")]
    [InlineData("bootLog")]
    public async Task Older_protocol_returns_only_the_requested_category_as_text(string category)
    {
        var messages = await McpRun.RunAsync(McpRun.InitializeWith("2025-03-26"),
            McpRun.Call("guidance", Tool, $$"""{"category":"{{category}}","language":"en"}"""));
        var result = McpRun.Reply(messages, "guidance")["result"]!;
        Assert.False((bool)result["isError"]!);
        Assert.Null(result["structuredContent"]);
        var data = JsonNode.Parse((string)result["content"]![0]!["text"]!)!;
        Assert.Equal(Expected.Where(row => row.Category == category).Select(row => row.Id),
            data["proposals"]!["value"]!.AsArray().Select(row => (string?)row!["id"]));
    }

    [Theory]
    [InlineData("""{"confirmed":true}""")]
    [InlineData("""{"confirmed":false}""")]
    [InlineData("""{"confirmed":null}""")]
    [InlineData("""{"command":"DO NOT ECHO THIS"}""")]
    [InlineData("""{"category":"DO NOT ECHO THIS"}""")]
    [InlineData("""{"language":"qps"}""")]
    [InlineData("""{"language":"klingon"}""")]
    [InlineData("""{"language":1}""")]
    [InlineData("""{"category":null}""")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Unknown_and_invalid_arguments_return_a_fixed_error_without_proposals(string arguments)
    {
        var messages = await McpRun.RunAsync(McpRun.Initialize, McpRun.Call("guidance", Tool, arguments));
        var result = McpRun.Reply(messages, "guidance")["result"]!;
        Assert.True((bool)result["isError"]!);
        Assert.Null(result["structuredContent"]);
        Assert.DoesNotContain("DO NOT ECHO THIS", result.ToJsonString(), StringComparison.Ordinal);
    }
}

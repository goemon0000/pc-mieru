using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcMieru.Core;

namespace PcMieru.Cli.Mcp;

internal sealed class WindowsAdminGuidanceTool(IRedactor redactor)
{
    public const string Name = "get_windows_admin_guidance";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    public const string SizeError = "Windows administrator guidance is too large; select a single category";

    private const string JapaneseInstruction = "必要な場合は、管理者として開いたターミナルでご自身で実行してください。";
    private const string EnglishInstruction = "If needed, run this yourself in a terminal opened as administrator.";
    private const string JapaneseCmdInstruction = "必要な場合は、管理者として開いたコマンド プロンプト（cmd）でご自身で実行してください。";
    private const string EnglishCmdInstruction = "If needed, run this yourself in Command Prompt (cmd) opened as administrator.";

    private static readonly Guidance[] Catalog =
    [
        new("security_recent", "securityLog", "wevtutil qe Security /rd:true /c:20 /f:text", "readsLog",
            "直近20件を手元で表示。共有前に個人情報を確認。",
            "Shows the last 20 entries locally. Review personal information before sharing."),
        new("sfc_verify", "systemFiles", "sfc /verifyonly", "checksIntegrity",
            "整合性の検査。修復は行わない。",
            "Checks integrity without repairing files."),
        new("sfc_repair", "systemFiles", "sfc /scannow", "mayRepair",
            "必要性を判断した場合の修復。保護システムファイルを変更し得る。",
            "Use when repair is warranted. May change protected system files."),
        new("dism_scan", "componentStore", "DISM /Online /Cleanup-Image /ScanHealth", "checksIntegrity",
            "コンポーネントストアを検査。時間がかかる場合がある。",
            "Scans the component store. This can take time."),
        new("dism_repair", "componentStore", "DISM /Online /Cleanup-Image /RestoreHealth", "mayRepair",
            "必要性を判断した場合の修復。システムを変更し、更新元と通信する場合がある。",
            "Use when repair is warranted. May change the system and contact an update source."),
        new("energy_report", "energy", "powercfg /energy /duration 60 /output \"%TEMP%\\pcmieru-energy.html\"", "writesReport",
            "PC がアイドルのときに実行すると HTML を作る。",
            "Writes an HTML report. Run while the PC is idle."),
        new("boot_log_recent", "bootLog",
            """wevtutil qe Microsoft-Windows-Diagnostics-Performance/Operational /q:"*[System[(EventID=100 or EventID=200)]]" /rd:true /c:20 /f:text""",
            "readsLog", "起動・終了の記録が閲覧できない場合の確認。",
            "Checks boot and shutdown records when they are inaccessible."),
    ];

    /// <summary>The tags the tool accepts: the provided languages (today ja and en); the schema and the check both read this one list.</summary>
    private static string LanguageEnum => string.Join(",", Strings.ProvidedLanguages.Select(l => "\"" + LanguageTags.ToTag(l) + "\""));

    public static JsonObject InputSchema() => JsonNode.Parse("""
        {"type":"object","additionalProperties":false,"properties":{
           "category":{"type":"string","enum":["securityLog","systemFiles","componentStore","energy","bootLog","all"],"default":"all","description":"Select the guidance topic. Default all."},
           "language":{"type":"string","enum":[
        """ + LanguageEnum + """
        ],"default":"ja","description":"Language tag of the guidance text; one of the listed values (surrounding spaces and letter case are ignored, pt_br is read as pt-BR). Default ja when omitted; the OS language is not used. The guidance text exists in Japanese and English only: ja returns Japanese, and every other listed tag returns the same English text as en. A value that is not listed is refused."}
        }}
        """)!.AsObject();

    public Func<CancellationToken, Task<JsonNode?>> Prepare(JsonNode? arguments)
    {
        if (arguments is JsonObject obj && obj.Any(pair => pair.Value is null || pair.Key is not ("category" or "language")))
        {
            throw new ToolException("administrator guidance accepts only category and language");
        }
        var args = new ToolArgs(arguments, "category", "language");
        var category = args.Text("category", 16) ?? "all";
        var language = args.Text("language", 16) ?? "ja";
        if (category != "all" && !Catalog.Any(item => item.Category == category))
        {
            throw new ToolException("category must be securityLog, systemFiles, componentStore, energy, bootLog or all");
        }
        if (Strings.CheckSelectable(language, allowPseudo: false, out var chosen) is { } languageProblem)
        {
            throw new ToolException("language " + languageProblem);
        }
        return ct => Task.FromResult<JsonNode?>(Project(category, chosen == Language.Ja, ct));
    }

    // The guidance text exists in ja and en only; other languages receive en. The schema enum and the check above follow Strings.ProvidedLanguages, so once more languages are switched on
    // they are accepted here and answered in English: `japanese` is false for all of them. Nothing here is translated.
    private JsonObject Project(string category, bool japanese, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var proposals = Catalog.Where(item => category == "all" || item.Category == category)
            .Select(item =>
            {
                var cmd = item.Id == "energy_report";
                var instruction = japanese
                    ? (cmd ? JapaneseCmdInstruction : JapaneseInstruction) + item.Japanese
                    : (cmd ? EnglishCmdInstruction : EnglishInstruction) + " " + item.English;
                return new AdminGuidanceProposal(item.Id, item.Category, item.Command, item.Effect, instruction);
            })
            .ToArray();
        var response = new JsonObject
        {
            ["takenAtUtc"] = JsonValue.Create(DateTime.UtcNow),
            ["redacted"] = true,
            ["coverage"] = new JsonArray(),
            ["truncated"] = false,
            ["warnings"] = new JsonArray(),
        };
        redactor.RedactJson(response);
        // Keep the fixed contract and command text exact even when a literal matches a local user or computer name.
        response["format"] = "pcm-win-admin-guidance/1";
        response["proposals"] = JsonSerializer.SerializeToNode(Value.Ok(proposals, "staticGuidance"), AdminGuidanceJson.Default.Proposals);
        if (!WindowsCrashTimelineTool.Fits(response))
        {
            throw new ToolException(SizeError);
        }
        return response;
    }

    private sealed record Guidance(string Id, string Category, string Command, string Effect, string Japanese, string English);
}

internal sealed record AdminGuidanceProposal(string Id, string Category, string Command, string Effect, string Instruction)
{
    public string Kind => "manualCommand";
    public bool RequiresAdministrator => true;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Value<AdminGuidanceProposal[]>), TypeInfoPropertyName = "Proposals")]
[JsonSerializable(typeof(AdminGuidanceProposal[]))]
internal partial class AdminGuidanceJson : JsonSerializerContext;

using System.Globalization;
using System.Text.Json.Nodes;
using PcMieru.Party.View;

namespace PcMieru.Cli.Mcp;

/// <summary>The view used where no game save is asked for (tests that do not care): there is none, and the real one of this user is never read.</summary>
internal sealed class NoPartyView : IReadOnlyPartyView
{
    public Task<PartyViewResult> ReadAsync(CancellationToken ct) =>
        Task.FromResult(new PartyViewResult(false, false, null, [], null, null, []));
}

/// <summary>
/// The answer of <c>get_parts_life</c> as JSON (<c>pcm-party-view/1</c>). Field names are the ones a model can read; nothing of the
/// save's own layout (window position, language, GPU names, story lines) is passed on, and no path is ever returned.
/// </summary>
internal static class PartyViewJson
{
    public const string Format = "pcm-party-view/1";

    public const string MissingHint = "No Parts Life save yet: it is made when the Parts Life window is opened for the first time.";

    public static JsonNode ToNode(PartyViewResult view)
    {
        var node = new JsonObject
        {
            ["format"] = Format,
            ["exists"] = view.Exists,
        };

        if (!view.Exists)
        {
            node["hint"] = view.OldAppSaveNotCarriedOver
                ? MissingHint + " An old app save is still there: the Parts Life window checks it for carry-over when it is opened and asks before carrying anything over (this tool carries nothing over)."
                : MissingHint;
        }
        else
        {
            node["readable"] = view.Readable;
            if (view.SavedAtUtc is { } saved)
            {
                node["savedAt"] = saved.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            }

            if (view.Story is { } story)
            {
                node["parts"] = new JsonArray(view.Parts.Select(p => (JsonNode?)new JsonObject
                {
                    ["id"] = p.Id,
                    ["kind"] = p.Kind,
                    ["level"] = p.Level,
                    ["progressToNextLevel"] = p.ProgressToNextLevel,
                }).ToArray());
                node["story"] = new JsonObject
                {
                    ["chapter"] = story.Chapter,
                    ["scene"] = story.Scene,
                    ["journey"] = story.Journey,
                };
                if (view.Adventure is { } adventure)
                {
                    node["adventure"] = new JsonObject
                    {
                        ["mode"] = adventure.Mode,
                        ["phase"] = adventure.Phase,
                        ["town"] = adventure.Town,
                        ["destination"] = adventure.Destination,
                        ["depth"] = adventure.Depth,
                        ["plannedDepth"] = adventure.PlannedDepth,
                        ["hp"] = adventure.Hp,
                        ["fatigue"] = adventure.Fatigue,
                        ["gold"] = adventure.Gold,
                        ["loot"] = adventure.Loot,
                        ["inventoryCount"] = adventure.InventoryCount,
                        ["expeditions"] = adventure.Expeditions,
                        ["returns"] = adventure.Returns,
                        ["wins"] = adventure.Wins,
                        ["losses"] = adventure.Losses,
                    };
                }
            }
        }

        node["oldAppSaveNotCarriedOver"] = view.OldAppSaveNotCarriedOver;
        node["warnings"] = new JsonArray(view.Warnings.Select(w => (JsonNode?)new JsonObject
        {
            ["code"] = w.Code,
            ["message"] = w.Message,
        }).ToArray());
        return node;
    }
}

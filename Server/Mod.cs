using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Models.Utils;

namespace MakeItFoundInRaid.Server;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.dezek.makeitfoundinraid.client";
    public string Name { get; init; } = "Make it found in raid";
    public string Author { get; init; } = "LocalMod";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("4.1.6");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~4.1.6");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
    public bool HasPrepatcher { get; init; } = false;
}

public record MarkRequest : IRequestData
{
    [JsonPropertyName("itemId")]
    public string? ItemId { get; init; }
}

[Injectable]
public class FirRouter(JsonUtil json, FirService service) : StaticRouter(json,
[
    new RouteAction<MarkRequest>("/makeitfoundinraid/mark", async (url, info, sessionId, output, ct) =>
        await service.Mark(info, sessionId, ct))
]) { }

[Injectable]
public class FirService(ProfileHelper profiles, SaveServer saves, HttpResponseUtil http)
{
    public async ValueTask<string> Mark(MarkRequest request, MongoId sessionId, CancellationToken ct)
    {
        Console.WriteLine("[FIR] Mark request received for item " + request.ItemId);
        if (request.ItemId is null || !MongoId.IsValidMongoId(request.ItemId) || !profiles.IsPlayer(sessionId))
            return http.NoBody(new { marked = false, reason = "Invalid item or profile" });

        // Search only the authenticated player's PMC inventory. Never touch other profiles,
        // trader assortments, item templates, or the database. Change only the selected ID.
        var item = profiles.GetPmcProfile(sessionId)?.Inventory?.Items
            ?.FirstOrDefault(i => string.Equals(i.Id.ToString(), request.ItemId, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return http.NoBody(new { marked = false, reason = "Item not in your PMC inventory" });

        item.Upd ??= new Upd();
        item.Upd.SpawnedInSession = true;
        await saves.SaveProfileAsync(sessionId, ct);
        Console.WriteLine("[FIR] Saved item " + request.ItemId + " with SpawnedInSession=true");
        return http.NoBody(new { marked = true, itemId = request.ItemId });
    }
}

using System.Net;
using System.Text.Json;

// Ce qu'on garde d'une connexion réussie.
public record LoginEvent(string EventId, string AgentId, string? AgentName, string? Ip, DateTime LoginTime);

// Le verdict pour un message : gardé, ignoré ou invalide.
public enum Verdict { Kept, Ignored, Invalid }
public record ParseResult(Verdict Verdict, string Reason, LoginEvent? Event = null);

// Lit un message de la WebSocket et décide quoi en faire.
public static class EventParser
{
    private const string TopicPrefix = "v2.audits.entitytype.AuthUser.entityid.";

    public static ParseResult Parse(string json)
    {
        // JSON cassé ? On rejette sans planter.
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return new(Verdict.Invalid, "JSON invalide"); }

        using (doc)
        {
            var root = doc.RootElement;

            // Le message est une "enveloppe" : { topicName, eventBody }.
            var topic = Text(root, "topicName");
            if (topic == null || !topic.StartsWith(TopicPrefix))
                return new(Verdict.Ignored, $"sujet non suivi ({topic ?? "aucun"})");  // heartbeat, etc.

            if (!root.TryGetProperty("eventBody", out var body) || body.ValueKind != JsonValueKind.Object)
                return new(Verdict.Invalid, "eventBody manquant");

            // On ne garde que les connexions RÉUSSIES.
            var action = Text(body, "action");
            var code = body.TryGetProperty("message", out var msg) ? Text(msg, "localizableMessageCode") : null;
            if (action != "Authenticate" || code != "USER_AUTH_SUCCESS")
                return new(Verdict.Ignored, $"pas une connexion réussie ({action} / {code})");

            // Sans id d'événement ni agent, on ne peut rien enregistrer.
            var eventId = Text(body, "id");
            var agentId = Text(body, "userId");
            if (eventId == null || agentId == null)
                return new(Verdict.Invalid, "id ou userId manquant");

            // Le nom de l'agent est dans entity.name (souvent son email).
            var name = body.TryGetProperty("entity", out var entity) ? Text(entity, "name") : null;

            // La date de l'événement, ou maintenant si elle manque.
            var time = DateTime.TryParse(Text(body, "eventTime"), out var t) ? t.ToUniversalTime() : DateTime.UtcNow;

            return new(Verdict.Kept, "connexion réussie", new LoginEvent(eventId, agentId, name, PickIp(body), time));
        }
    }

    // remoteIp est une LISTE : on préfère la première IP publique,
    // sinon la première IP valide (même privée), sinon null.
    private static string? PickIp(JsonElement body)
    {
        if (!body.TryGetProperty("remoteIp", out var list) || list.ValueKind != JsonValueKind.Array)
            return null;

        string? fallback = null;
        foreach (var item in list.EnumerateArray())
        {
            var ip = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            var kind = IpClassifier.Classify(ip);

            if (kind is IpKind.Public or IpKind.Documentation) return ip;
            if (kind == IpKind.Private) fallback ??= ip;
        }
        return fallback;
    }

    // Lit un champ texte, ou null s'il n'existe pas.
    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}

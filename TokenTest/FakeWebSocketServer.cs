using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Un faux serveur WebSocket local, qui imite celui de Genesys.
// Il envoie des scénarios de test, puis coupe la connexion de temps en temps.
public static class FakeWebSocketServer
{
    public const string Url = "ws://localhost:5099/";

    // Coupe la connexion au bout de ce délai, pour tester la reconnexion.
    private static readonly TimeSpan DropAfter = TimeSpan.FromSeconds(30);

    public static async Task RunAsync(Func<string[]> agents, CancellationToken stop)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add("http://localhost:5099/");
        listener.Start();

        try
        {
            // On accepte les connexions les unes après les autres (une par reconnexion).
            for (var n = 1; !stop.IsCancellationRequested; n++)
            {
                var context = await listener.GetContextAsync().WaitAsync(stop);
                var ws = (await context.AcceptWebSocketAsync(null)).WebSocket;
                Console.WriteLine($"[FAUX SERVEUR] connexion n°{n} acceptée");

                // Les scénarios de test seulement à la 1re connexion, et s'il y a des agents.
                if (n == 1 && agents().Length > 0) await SendScenarios(ws, agents(), stop);

                await SendRandomLogins(ws, agents, stop);

                // On coupe brutalement, comme une panne réseau.
                Console.WriteLine("[FAUX SERVEUR] coupure volontaire de la connexion");
                ws.Abort();
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
    }

    private static async Task SendScenarios(WebSocket ws, string[] userIds, CancellationToken stop)
    {
        var a = userIds[0];
        var b = userIds[^1];

        // Un événement qu'on enverra deux fois, pour tester les doublons.
        var twice = Json(Login(b, ["8.8.4.4"]));

        string[] scenarios =
        [
            Heartbeat(),
            twice,                                                                 // 1re fois
            twice,                                                                 // 2e fois -> doublon
            Json(Login(a, ["8.8.8.8"])),                                           // connexion normale
            Json(Login(a, ["8.8.8.8"])),                                           // même IP -> cache
            Json(Login(b, ["10.0.0.5", "1.1.1.1"])),                               // plusieurs IP -> la publique
            Json(Login(b, ["192.168.1.20"])),                                      // IP privée seule
            Json(Login(a, ["192.0.2.10"])),                                        // IP de l'exemple du PDF -> simulée
            Json(Login(a, [])),                                                    // pas d'IP
            Json(Login(a, ["n'importe quoi"])),                                    // IP invalide
            Json(Login(b, ["8.8.8.8"], action: "Logout")),                         // déconnexion -> ignorée
            Json(Login(b, ["8.8.8.8"], code: "USER_AUTH_FAILURE")),                // échec -> ignoré
            """{ "topicName": "v2.audits.entitytype.AuthUser", "eventBody": { """, // JSON cassé
            Json(new { topicName = $"v2.audits.entitytype.AuthUser.entityid.{a}" }), // pas d'eventBody
        ];

        foreach (var s in scenarios)
        {
            await Task.Delay(1000, stop);
            await Send(ws, s);
        }
    }

    // Un heartbeat toutes les 4 s et une connexion au hasard toutes les 8 s, jusqu'à la coupure.
    private static async Task SendRandomLogins(WebSocket ws, Func<string[]> agents, CancellationToken stop)
    {
        string[] ips = ["8.8.8.8", "1.1.1.1", "192.0.2.10", "192.0.2.11", "192.0.2.12", "192.0.2.13"];
        var end = DateTime.UtcNow + DropAfter;

        for (var tick = 1; DateTime.UtcNow < end; tick++)
        {
            await Task.Delay(4000, stop);
            await Send(ws, Heartbeat());

            // Seulement pour les agents surveillés à cet instant.
            var userIds = agents();
            if (tick % 2 == 0 && userIds.Length > 0)
            {
                var who = userIds[Random.Shared.Next(userIds.Length)];
                var ip = ips[Random.Shared.Next(ips.Length)];
                await Send(ws, Json(Login(who, [ip])));
            }
        }
    }

    private static string Heartbeat() =>
        Json(new { topicName = "channel.metadata", eventBody = new { message = "WebSocket Heartbeat" } });

    private static Task Send(WebSocket ws, string text) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    // Un événement de connexion, comme ceux de Genesys.
    private static object Login(string userId, string[] ips, string action = "Authenticate", string code = "USER_AUTH_SUCCESS") => new
    {
        topicName = $"v2.audits.entitytype.AuthUser.entityid.{userId}",
        eventBody = new
        {
            id = Guid.NewGuid().ToString(),
            userId,
            remoteIp = ips,
            eventTime = DateTime.UtcNow.ToString("O"),
            action,
            message = new { localizableMessageCode = code },
            entity = new { id = userId, name = $"{userId}@example.com" },
        },
    };

    private static string Json(object o) => JsonSerializer.Serialize(o);
}

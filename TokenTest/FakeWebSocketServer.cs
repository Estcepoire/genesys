using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Un faux serveur WebSocket local, qui imite celui de Genesys.
// Chaque seconde, il envoie un message différent pour tester tous les cas.
public static class FakeWebSocketServer
{
    public const string Url = "ws://localhost:5099/";

    public static async Task RunAsync(string[] userIds, CancellationToken stop)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add("http://localhost:5099/");
        listener.Start();

        try
        {
            // On attend que notre client se connecte.
            var context = await listener.GetContextAsync().WaitAsync(stop);
            var ws = (await context.AcceptWebSocketAsync(null)).WebSocket;

            var a = userIds[0];
            var b = userIds[^1];

            // Un événement qu'on enverra deux fois, pour tester les doublons.
            var twice = Json(Login(b, ["8.8.4.4"]));

            // La liste des scénarios, envoyés l'un après l'autre.
            string[] scenarios =
            [
                Json(new { topicName = "channel.metadata", eventBody = new { message = "WebSocket Heartbeat" } }),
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
                await ws.SendAsync(Encoding.UTF8.GetBytes(s), WebSocketMessageType.Text, true, CancellationToken.None);
            }

            // Ensuite, une connexion au hasard toutes les 8 secondes.
            string[] ips = ["8.8.8.8", "1.1.1.1", "192.0.2.10", "192.0.2.11", "192.0.2.12", "192.0.2.13"];
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(8000, stop);
                var who = userIds[Random.Shared.Next(userIds.Length)];
                var ip = ips[Random.Shared.Next(ips.Length)];
                await ws.SendAsync(Encoding.UTF8.GetBytes(Json(Login(who, [ip]))), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
    }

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

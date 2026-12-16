using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Un faux serveur WebSocket local, qui imite celui de Genesys.
// Il envoie un heartbeat toutes les 2 s, et un faux événement de connexion toutes les 3 s.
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

            for (var tick = 1; !stop.IsCancellationRequested; tick++)
            {
                await Task.Delay(1000, stop);

                if (tick % 2 == 0)
                    await Send(ws, new { topicName = "channel.metadata", eventBody = new { message = "WebSocket Heartbeat" } });

                if (tick % 3 == 0)
                    await Send(ws, FakeLogin(userIds[tick / 3 % userIds.Length]));
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
    }

    // Un événement d'authentification réussie, comme ceux de Genesys.
    private static object FakeLogin(string userId) => new
    {
        topicName = $"v2.audits.entitytype.AuthUser.entityid.{userId}",
        eventBody = new
        {
            id = Guid.NewGuid().ToString(),
            userId,
            remoteIp = new[] { "8.8.8.8" },
            eventTime = DateTime.UtcNow.ToString("O"),
            action = "Authenticate",
            message = new { localizableMessageCode = "USER_AUTH_SUCCESS" },
        },
    };

    private static Task Send(WebSocket ws, object body) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)), WebSocketMessageType.Text, true, CancellationToken.None);
}

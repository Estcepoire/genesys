using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;

// Un canal de notifications : son id et l'adresse WebSocket où l'écouter.
public record Channel(string Id, string ConnectUri);

// Crée un canal, s'abonne aux agents, puis écoute la WebSocket.
public class NotificationClient
{
    private readonly HttpClient _http;
    private readonly TokenProvider _tokens;
    private readonly string _apiBase;
    private readonly GeoLocator _geo;

    // Appelé après chaque connexion enregistrée (pour prévenir le tableau de bord).
    public Func<Task>? OnSaved { get; set; }

    public NotificationClient(HttpClient http, TokenProvider tokens, string apiBase, GeoLocator geo)
    {
        _http = http;
        _tokens = tokens;
        _apiBase = apiBase;
        _geo = geo;
    }

    // 1. Créer le canal.
    public async Task<Channel> CreateChannelAsync()
    {
        var request = await NewRequest(HttpMethod.Post, "/api/v2/notifications/channels");
        var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Channel>())!;
    }

    // 2. S'abonner : un sujet par agent, tous sur le même canal.
    public async Task SubscribeAsync(string channelId, IEnumerable<string> userIds)
    {
        var topics = userIds.Select(id => new { id = $"v2.audits.entitytype.AuthUser.entityid.{id}" }).ToList();

        var request = await NewRequest(HttpMethod.Post, $"/api/v2/notifications/channels/{channelId}/subscriptions");
        request.Content = JsonContent.Create(topics);

        var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Console.WriteLine($"Abonné à {topics.Count} agent(s)");
    }

    // 3. Ouvrir la WebSocket et afficher chaque message reçu.
    public async Task ListenAsync(string connectUri, CancellationToken stop)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(connectUri), stop);
        Console.WriteLine("WebSocket connectée, en écoute...\n");

        var buffer = new byte[16 * 1024];
        var message = new StringBuilder();

        while (ws.State == WebSocketState.Open && !stop.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            try { result = await ws.ReceiveAsync(buffer, stop); }
            catch (OperationCanceledException) { break; }

            if (result.MessageType == WebSocketMessageType.Close) break;

            // Un message peut arriver en plusieurs morceaux : on les recolle.
            message.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (!result.EndOfMessage) continue;

            await ShowAsync(message.ToString());
            message.Clear();
        }

        Console.WriteLine("\nWebSocket fermée");
    }

    // On analyse chaque message, on localise l'IP, et on affiche le verdict.
    private async Task ShowAsync(string json)
    {
        var r = EventParser.Parse(json);
        var time = $"{DateTime.Now:HH:mm:ss}";

        switch (r.Verdict)
        {
            case Verdict.Kept:
                var e = r.Event!;
                Console.WriteLine($"{time}  [OK] {e.AgentName ?? e.AgentId} connecté depuis {e.Ip ?? "IP inconnue"}");
                var geo = await _geo.LocateAsync(e.Ip);
                Console.WriteLine(geo == null
                    ? "     lieu : localisation inconnue"
                    : $"     lieu : {geo.City}, {geo.Region}, {geo.Country} ({geo.Latitude}, {geo.Longitude})");

                // On enregistre, sauf si l'événement est déjà en base.
                var saved = await LoginStore.SaveAsync(e, geo);
                Console.WriteLine(saved ? "     [BASE] enregistré" : $"     [DOUBLON] doublon ignoré ({e.EventId[..8]})");
                if (saved && OnSaved != null) await OnSaved();
                break;
            case Verdict.Ignored:
                Console.WriteLine($"{time}  [IGNORE] ignoré : {r.Reason}");
                break;
            case Verdict.Invalid:
                Console.WriteLine($"{time}  [REJET] rejeté : {r.Reason}");
                break;
        }
    }

    // Requête avec le jeton Bearer déjà mis.
    private async Task<HttpRequestMessage> NewRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, _apiBase + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync());
        return request;
    }
}

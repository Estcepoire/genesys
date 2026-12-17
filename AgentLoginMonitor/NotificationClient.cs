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
        var response = await SendAsync(HttpMethod.Post, "/api/v2/notifications/channels", null);
        return (await response.Content.ReadFromJsonAsync<Channel>())!;
    }

    // 2. S'abonner : un sujet par agent, tous sur le même canal.
    // PUT remplace toute la liste : ajouter ET retirer un agent passent par là.
    public async Task SetSubscriptionsAsync(string channelId, IEnumerable<string> userIds)
    {
        var topics = userIds.Select(id => new { id = $"v2.audits.entitytype.AuthUser.entityid.{id}" }).ToList();
        await SendAsync(HttpMethod.Put, $"/api/v2/notifications/channels/{channelId}/subscriptions", topics);
        Console.WriteLine($"Abonné à {topics.Count} agent(s)");
    }

    // 3. Ouvrir la WebSocket et traiter chaque message.
    // Se termine normalement seulement si "stop" est demandé ; sinon lève une erreur
    // (coupure, silence trop long...) pour que le Monitor se reconnecte.
    public async Task ListenAsync(string connectUri, TimeSpan silenceLimit, CancellationToken stop)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(connectUri), stop);
        Console.WriteLine("WebSocket connectée, en écoute...\n");

        var buffer = new byte[16 * 1024];
        var message = new StringBuilder();

        while (!stop.IsCancellationRequested)
        {
            // Si rien n'arrive (pas même un heartbeat) pendant "silenceLimit", la connexion est morte.
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
            silence.CancelAfter(silenceLimit);

            WebSocketReceiveResult result;
            try { result = await ws.ReceiveAsync(buffer, silence.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                throw new TimeoutException($"aucun message depuis {silenceLimit.TotalSeconds} s");
            }

            if (result.MessageType == WebSocketMessageType.Close)
                throw new WebSocketException("fermée par le serveur");

            // Un message peut arriver en plusieurs morceaux : on les recolle.
            message.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (!result.EndOfMessage) continue;

            var json = message.ToString();
            message.Clear();

            // Genesys prévient avant de fermer : on n'attend pas, on se reconnecte.
            if (json.Contains("v2.system.socket_closing"))
                throw new WebSocketException("fermeture annoncée par Genesys");

            // Un message qui pose problème ne doit pas couper toute l'écoute.
            try { await ProcessAsync(json); }
            catch (Exception ex) { Console.WriteLine($"[ERREUR] traitement d'un message : {ex.Message}"); }
        }
    }

    // Traite un message (venu de la WebSocket ou du simulateur) et renvoie le verdict.
    public async Task<string> ProcessAsync(string json)
    {
        var r = EventParser.Parse(json);
        var result = r.Verdict switch
        {
            Verdict.Ignored => $"[IGNORE] {r.Reason}",
            Verdict.Invalid => $"[REJET] {r.Reason}",
            _ => await KeepAsync(r.Event!),
        };

        Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {result}");
        return result;
    }

    // Connexion réussie : vérifier l'agent, localiser, enregistrer, prévenir la page.
    private async Task<string> KeepAsync(LoginEvent e)
    {
        // Un agent qu'on ne surveille pas (ou plus) : on ignore.
        if (!await LoginStore.IsMonitoredAsync(e.AgentId))
            return $"[IGNORE] agent {e.AgentId} non surveillé";

        var geo = await _geo.LocateAsync(e.Ip);
        var place = geo == null ? "localisation inconnue" : $"{geo.City}, {geo.Country}";

        // On enregistre, sauf si l'événement est déjà en base.
        if (!await LoginStore.SaveAsync(e, geo))
            return $"[DOUBLON] événement {e.EventId} déjà enregistré";

        if (OnSaved != null) await OnSaved();
        return $"[OK] {e.AgentId} depuis {e.Ip ?? "IP inconnue"} : {place}";
    }

    // Envoie une requête avec le jeton ; si 401, prend un jeton neuf et réessaie une fois.
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body)
    {
        for (var essai = 1; ; essai++)
        {
            var request = new HttpRequestMessage(method, _apiBase + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync());
            if (body != null) request.Content = JsonContent.Create(body);

            var response = await _http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && essai == 1)
            {
                _tokens.Invalidate();
                continue;
            }

            response.EnsureSuccessStatusCode();
            return response;
        }
    }
}

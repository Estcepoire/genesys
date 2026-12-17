using Microsoft.AspNetCore.SignalR;

// Le canal SignalR vers les navigateurs (le serveur parle, la page écoute).
public class DashboardHub : Hub;

// Tourne en arrière-plan : fait les étapes 2 à 6 en continu.
public class Monitor : BackgroundService
{
    private readonly IHubContext<DashboardHub> _hub;

    // Les agents surveillés et l'état de la connexion, lus par l'API.
    public List<User> Agents { get; private set; } = [];
    public string Status { get; private set; } = "Démarrage";

    public Monitor(IHubContext<DashboardHub> hub) => _hub = hub;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var clientId = Environment.GetEnvironmentVariable("GENESYS_CLIENT_ID");
        var secret = Environment.GetEnvironmentVariable("GENESYS_SECRET");
        var demo = string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret);

        // Même choix qu'avant : faux serveur ou vrai Genesys.
        var http = demo ? new HttpClient(new FakeGenesys()) : new HttpClient();
        var tokens = demo
            ? new TokenProvider(http, "https://fake/oauth/token", "demo", "demo", TimeSpan.FromSeconds(1))
            : new TokenProvider(http, "https://login.euw2.pure.cloud/oauth/token", clientId!, secret!, TimeSpan.FromSeconds(60));
        var apiBase = demo ? "https://fake" : "https://api.euw2.pure.cloud";

        // Pour l'instant, on surveille les 2 premiers agents.
        var all = await new UsersClient(http, tokens, apiBase).GetAllAsync(pageSize: 25);
        Agents = all.Take(2).ToList();
        var ids = Agents.Select(a => a.Id).ToArray();

        var fakeServer = demo ? FakeWebSocketServer.RunAsync(ids, stop) : Task.CompletedTask;

        var notifications = new NotificationClient(http, tokens, apiBase, new GeoLocator(new HttpClient()));

        // Après chaque enregistrement, on prévient tous les navigateurs ouverts.
        notifications.OnSaved = () => _hub.Clients.All.SendAsync("LoginSaved");

        await SetStatus("Connexion");
        var channel = await notifications.CreateChannelAsync();
        await notifications.SubscribeAsync(channel.Id, ids);

        await SetStatus("Connecté");
        await notifications.ListenAsync(channel.ConnectUri, stop);
        await SetStatus("Déconnecté");

        await fakeServer;
    }

    // Change l'état et prévient les navigateurs.
    private async Task SetStatus(string status)
    {
        Status = status;
        await _hub.Clients.All.SendAsync("StatusChanged", status);
    }
}

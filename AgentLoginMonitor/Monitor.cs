using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;

// Le canal SignalR vers les navigateurs (le serveur parle, la page écoute).
public class DashboardHub : Hub;

// Tourne en arrière-plan : écoute Genesys en continu et se reconnecte tout seul.
public class Monitor : BackgroundService
{
    // Un canal Genesys expire après 24 h : on en recrée un avant.
    private static readonly TimeSpan ChannelLifetime = TimeSpan.FromHours(23);

    // Attente maximale entre deux tentatives de reconnexion.
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    private readonly IHubContext<DashboardHub> _hub;

    // Les agents surveillés et l'état de la connexion, lus par l'API.
    public List<User> Agents { get; private set; } = [];
    public string Status { get; private set; } = "Démarrage";

    // Pour la page "Agents" : chercher dans les utilisateurs Genesys.
    public UsersClient? Users { get; private set; }

    // Le canal en cours, pour changer les abonnements sans se reconnecter.
    private NotificationClient? _notifications;
    private string? _channelId;

    private readonly IConfiguration _config;

    public Monitor(IHubContext<DashboardHub> hub, IConfiguration config)
    {
        _hub = hub;
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Tout vient de la configuration : appsettings.json, user-secrets ou variables d'environnement.
        var clientId = _config["Genesys:ClientId"];
        var secret = _config["Genesys:ClientSecret"];
        var region = _config["Genesys:Region"] ?? "euw2.pure.cloud";
        var demo = string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret);

        // Même choix qu'avant : faux serveur ou vrai Genesys.
        var http = demo ? new HttpClient(new FakeGenesys()) : new HttpClient();
        var tokens = demo
            ? new TokenProvider(http, "https://fake/oauth/token", "demo", "demo", TimeSpan.FromSeconds(1))
            : new TokenProvider(http, $"https://login.{region}/oauth/token", clientId!, secret!, TimeSpan.FromSeconds(60));
        var apiBase = demo ? "https://fake" : $"https://api.{region}";

        // Genesys envoie un heartbeat toutes les 30 s ; le faux serveur toutes les 4 s.
        var silenceLimit = demo ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(90);

        var notifications = new NotificationClient(http, tokens, apiBase, new GeoLocator(new HttpClient()));
        notifications.OnSaved = () => _hub.Clients.All.SendAsync("LoginSaved");
        _notifications = notifications;
        Users = new UsersClient(http, tokens, apiBase);

        // Les agents choisis sont en base : ils survivent au redémarrage.
        Agents = await LoadAgentsAsync();

        // En démo, le faux serveur envoie des connexions pour les agents surveillés du moment.
        var fakeServer = demo
            ? FakeWebSocketServer.RunAsync(() => Agents.Select(a => a.Id).ToArray(), stop)
            : Task.CompletedTask;
        var failures = 0;

        while (!stop.IsCancellationRequested)
        {
            try
            {
                await SetStatus(failures == 0 ? "Connexion" : "Reconnexion");

                // À chaque (re)connexion : nouveau canal, abonnements, puis écoute.
                var channel = await notifications.CreateChannelAsync();
                _channelId = channel.Id;
                await notifications.SetSubscriptionsAsync(channel.Id, Agents.Select(a => a.Id));
                await SetStatus("Connecté");
                failures = 0;

                // On arrête cette session avant l'expiration du canal.
                using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
                session.CancelAfter(ChannelLifetime);
                await notifications.ListenAsync(channel.ConnectUri, silenceLimit, session.Token);

                if (!stop.IsCancellationRequested)
                    Console.WriteLine("[INFO] canal bientôt expiré, on en crée un nouveau");
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                // Toute panne temporaire : on attend un peu, puis on recommence.
                failures++;
                var wait = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, failures), MaxWait.TotalSeconds));
                Console.WriteLine($"[PANNE] {ex.GetType().Name} : {ex.Message}. Nouvel essai dans {wait.TotalSeconds} s");

                await SetStatus("Déconnecté");
                try { await Task.Delay(wait, stop); } catch (OperationCanceledException) { break; }
            }
        }

        await fakeServer;
    }

    // Le simulateur : injecte un message comme s'il venait de la WebSocket.
    public Task<string> SimulateAsync(string json) =>
        _notifications?.ProcessAsync(json) ?? Task.FromResult("[REJET] application pas encore prête");

    // Appelé quand l'administrateur ajoute ou retire un agent.
    public async Task ReloadAgentsAsync()
    {
        Agents = await LoadAgentsAsync();

        // Si on est connecté, on met à jour les abonnements tout de suite.
        if (_notifications != null && _channelId != null && Status == "Connecté")
            await _notifications.SetSubscriptionsAsync(_channelId, Agents.Select(a => a.Id));

        await _hub.Clients.All.SendAsync("LoginSaved");
    }

    private static async Task<List<User>> LoadAgentsAsync()
    {
        await using var db = new AppDb();
        return await db.Agents.OrderBy(a => a.Name).Select(a => new User(a.Id, a.Name, a.Email)).ToListAsync();
    }

    // Change l'état et prévient les navigateurs.
    private async Task SetStatus(string status)
    {
        Status = status;
        await _hub.Clients.All.SendAsync("StatusChanged", status);
    }
}

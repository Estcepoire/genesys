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

        // Genesys envoie un heartbeat toutes les 30 s ; le faux serveur toutes les 4 s.
        var silenceLimit = demo ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(90);

        var notifications = new NotificationClient(http, tokens, apiBase, new GeoLocator(new HttpClient()));
        notifications.OnSaved = () => _hub.Clients.All.SendAsync("LoginSaved");

        Task fakeServer = Task.CompletedTask;
        var failures = 0;

        while (!stop.IsCancellationRequested)
        {
            try
            {
                await SetStatus(failures == 0 ? "Connexion" : "Reconnexion");

                // La liste des agents (une fois, au premier passage réussi).
                if (Agents.Count == 0)
                {
                    var all = await new UsersClient(http, tokens, apiBase).GetAllAsync(pageSize: 25);
                    Agents = all.Take(2).ToList();
                    if (demo) fakeServer = FakeWebSocketServer.RunAsync(Agents.Select(a => a.Id).ToArray(), stop);
                }

                // À chaque (re)connexion : nouveau canal, abonnements, puis écoute.
                var channel = await notifications.CreateChannelAsync();
                await notifications.SubscribeAsync(channel.Id, Agents.Select(a => a.Id));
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

    // Change l'état et prévient les navigateurs.
    private async Task SetStatus(string status)
    {
        Status = status;
        await _hub.Clients.All.SendAsync("StatusChanged", status);
    }
}

using Microsoft.EntityFrameworkCore;

// Crée la base ou la met à jour (migrations) avant tout.
await using (var db = new AppDb())
    await db.Database.MigrateAsync();

Console.WriteLine($"Base : {await LoginStore.CountAsync()} connexion(s) déjà enregistrée(s)\n");

// On récupère les identifiants depuis le terminal, jamais depuis le code.
var clientId = Environment.GetEnvironmentVariable("GENESYS_CLIENT_ID");
var secret = Environment.GetEnvironmentVariable("GENESYS_SECRET");

HttpClient http;
TokenProvider tokens;
string apiBase;

if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret))
{
    // Pas d'identifiants ? On teste avec le faux serveur.
    Console.WriteLine("Mode DÉMO (faux serveur)\n");
    http = new HttpClient(new FakeGenesys());
    tokens = new TokenProvider(http, "https://fake/oauth/token", "demo", "demo", TimeSpan.FromSeconds(1));
    apiBase = "https://fake";
}
else
{
    // Identifiants présents : on parle au vrai Genesys.
    Console.WriteLine("Mode RÉEL (Genesys Cloud euw2)\n");
    http = new HttpClient();
    tokens = new TokenProvider(http, "https://login.euw2.pure.cloud/oauth/token", clientId, secret, TimeSpan.FromSeconds(60));
    apiBase = "https://api.euw2.pure.cloud";
}

// Étape 2 : tous les utilisateurs, par pages de 3 (petit, pour bien voir la pagination).
var users = new UsersClient(http, tokens, apiBase);
var all = await users.GetAllAsync(pageSize: 3);

Console.WriteLine($"{all.Count} utilisateurs trouvés\n");

// Étape 3 : on surveille les 2 premiers agents pendant 17 secondes.
var monitored = all.Take(2).Select(u => u.Id).ToArray();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(17));

// En mode démo, on démarre le faux serveur WebSocket en parallèle.
var fakeServer = apiBase == "https://fake" ? FakeWebSocketServer.RunAsync(monitored, stop.Token) : Task.CompletedTask;

// Le géolocaliseur utilise un HttpClient normal : ipapi.co est un vrai service.
var geo = new GeoLocator(new HttpClient());
var notifications = new NotificationClient(http, tokens, apiBase, geo);
var channel = await notifications.CreateChannelAsync();
Console.WriteLine($"Canal créé : {channel.Id}");

await notifications.SubscribeAsync(channel.Id, monitored);
await notifications.ListenAsync(channel.ConnectUri, stop.Token);
await fakeServer;

// Étape 6 : l'historique en base, de la plus récente à la plus ancienne.
Console.WriteLine($"\nHistorique ({await LoginStore.CountAsync()} connexions en base), 5 dernières :");
foreach (var l in await LoginStore.LatestAsync(5))
    Console.WriteLine($"  {l.LoginDateTime.ToLocalTime():HH:mm:ss}  {l.AgentId,-3} {l.IpAddress ?? "—",-13} {l.City ?? "inconnue"}");

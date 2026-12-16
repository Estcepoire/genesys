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

Console.WriteLine($"\n{all.Count} utilisateurs au total :");
foreach (var u in all)
    Console.WriteLine($"  {u.Id,-5} {u.Name,-15} {u.Email}");

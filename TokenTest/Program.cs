// On récupère les identifiants depuis le terminal, jamais depuis le code.
var clientId = Environment.GetEnvironmentVariable("GENESYS_CLIENT_ID");
var secret = Environment.GetEnvironmentVariable("GENESYS_SECRET");

TokenProvider tokens;

if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret))
{
    // Pas d'identifiants ? On teste avec le faux serveur.
    Console.WriteLine("Mode DÉMO (faux serveur, jetons valables 5 s)\n");
    tokens = new TokenProvider(new HttpClient(new FakeGenesys()), "https://fake/oauth/token",
        "demo", "demo", margin: TimeSpan.FromSeconds(1));
}
else
{
    // Identifiants présents : on parle au vrai Genesys.
    Console.WriteLine("Mode RÉEL (Genesys Cloud euw2)\n");
    tokens = new TokenProvider(new HttpClient(), "https://login.euw2.pure.cloud/oauth/token",
        clientId, secret, margin: TimeSpan.FromSeconds(60));
}

// On fait comme si on appelait l'API 8 fois, une fois par seconde.
for (var i = 1; i <= 8; i++)
{
    Console.WriteLine($"Appel API n°{i} à {DateTime.Now:HH:mm:ss}");
    var token = await tokens.GetTokenAsync();

    // On n'affiche que le début du jeton, pas besoin de plus.
    Console.WriteLine($"  jeton utilisé : {token[..Math.Min(12, token.Length)]}…\n");
    await Task.Delay(1000);
}

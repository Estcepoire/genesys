using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

// Les tests partagent le même fichier de base : on les lance l'un après l'autre.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

// Les 10 scénarios de la section 7 du PDF, un ou plusieurs tests chacun.
public class ScenarioTests : IAsyncLifetime
{
    // Une base vide avec deux agents surveillés, avant chaque test.
    public async Task InitializeAsync()
    {
        await using var db = new AppDb();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        db.Agents.Add(new MonitoredAgent { Id = "u1", Name = "Alice Rakoto", Email = "alice@example.com" });
        db.Agents.Add(new MonitoredAgent { Id = "u2", Name = "Bob Randria", Email = "bob@example.com" });
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // --- Outils ---

    // Un faux service de géolocalisation : répond "Testland", ou tombe en panne.
    private class FakeGeoService(bool down) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            if (down) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var json = """{"country_name":"Testland","region":"Nord","city":"Testville","latitude":1.5,"longitude":2.5}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    // Le même circuit que la WebSocket, avec une géolocalisation contrôlée.
    private static NotificationClient Pipeline(bool geoDown = false) =>
        new(new HttpClient(), null!, "", new GeoLocator(new HttpClient(new FakeGeoService(geoDown))));

    private static string Login(string agentId, string[] ips, string? id = null,
        string action = "Authenticate", string code = "USER_AUTH_SUCCESS", DateTime? at = null) =>
        JsonSerializer.Serialize(new
        {
            topicName = $"v2.audits.entitytype.AuthUser.entityid.{agentId}",
            eventBody = new
            {
                id = id ?? Guid.NewGuid().ToString(),
                userId = agentId,
                remoteIp = ips,
                eventTime = (at ?? DateTime.UtcNow).ToString("O"),
                action,
                message = new { localizableMessageCode = code },
                entity = new { id = agentId, name = $"{agentId}@example.com" },
            },
        });

    private static async Task<List<LoginRecord>> Stored()
    {
        await using var db = new AppDb();
        return await db.Logins.OrderBy(l => l.LoginDateTime).ToListAsync();
    }

    // --- 1. Connexion réussie : la localisation est enregistrée ---
    [Fact]
    public async Task Scenario1_connexion_reussie()
    {
        var result = await Pipeline().ProcessAsync(Login("u1", ["8.8.8.8"]));

        Assert.StartsWith("[OK]", result);
        var l = Assert.Single(await Stored());
        Assert.Equal("Alice Rakoto", l.AgentName);
        Assert.Equal("8.8.8.8", l.IpAddress);
        Assert.Equal("Testville", l.City);
    }

    // --- 2. Autre IP : la dernière position change, l'ancienne reste ---
    [Fact]
    public async Task Scenario2_connexion_depuis_une_autre_ip()
    {
        var p = Pipeline();
        await p.ProcessAsync(Login("u1", ["8.8.8.8"], at: DateTime.UtcNow.AddHours(-1)));
        await p.ProcessAsync(Login("u1", ["1.1.1.1"]));

        var all = await Stored();
        Assert.Equal(["8.8.8.8", "1.1.1.1"], all.Select(l => l.IpAddress));
    }

    // --- 3. Plusieurs agents : chaque connexion va au bon agent ---
    [Fact]
    public async Task Scenario3_plusieurs_agents()
    {
        var p = Pipeline();
        await p.ProcessAsync(Login("u1", ["8.8.8.8"]));
        await p.ProcessAsync(Login("u2", ["1.1.1.1"]));

        var byAgent = (await Stored()).ToDictionary(l => l.AgentId, l => l.IpAddress);
        Assert.Equal("8.8.8.8", byAgent["u1"]);
        Assert.Equal("1.1.1.1", byAgent["u2"]);
    }

    // --- 4. Même événement reçu deux fois : un seul enregistrement ---
    [Fact]
    public async Task Scenario4_doublon()
    {
        var p = Pipeline();
        var json = Login("u1", ["8.8.8.8"], id: "540ce2f2-de7a-4806-9d78-b6de7f5ba824");

        Assert.StartsWith("[OK]", await p.ProcessAsync(json));
        Assert.StartsWith("[DOUBLON]", await p.ProcessAsync(json));
        Assert.Single(await Stored());
    }

    // --- 5. IP manquante : localisation inconnue ---
    [Theory]
    [InlineData("")]                  // liste vide
    [InlineData("pas-une-ip")]        // IP invalide
    [InlineData("192.168.1.20")]      // IP privée : enregistrée mais pas localisable
    public async Task Scenario5_ip_manquante_ou_inutilisable(string ip)
    {
        var ips = ip == "" ? Array.Empty<string>() : [ip];
        await Pipeline().ProcessAsync(Login("u1", ips));

        var l = Assert.Single(await Stored());
        Assert.Null(l.Country);
    }

    // --- 6. Géolocalisation en panne : l'application continue ---
    [Fact]
    public async Task Scenario6_geolocalisation_en_panne()
    {
        var result = await Pipeline(geoDown: true).ProcessAsync(Login("u1", ["8.8.8.8"]));

        Assert.StartsWith("[OK]", result);
        var l = Assert.Single(await Stored());
        Assert.Equal("8.8.8.8", l.IpAddress);
        Assert.Null(l.Country);
    }

    // --- 7. WebSocket coupée ou silencieuse : l'écoute s'arrête en erreur (le Monitor se reconnecte) ---
    [Fact]
    public async Task Scenario7_websocket_silencieuse_detectee()
    {
        // Un serveur qui accepte la connexion puis ne dit plus rien.
        var listener = new HttpListener();
        listener.Prefixes.Add("http://localhost:5199/");
        listener.Start();
        var server = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            await ctx.AcceptWebSocketAsync(null);
            await Task.Delay(5000);
        });

        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                Pipeline().ListenAsync("ws://localhost:5199/", TimeSpan.FromSeconds(1), CancellationToken.None));
        }
        finally { listener.Stop(); }
    }

    // --- 8. Jeton expiré : un nouveau est demandé ---
    [Fact]
    public async Task Scenario8_jeton_expire_renouvele()
    {
        // FakeGenesys donne des jetons de 5 s ; avec une marge de 5 s, chacun est déjà "expiré".
        var tokens = new TokenProvider(new HttpClient(new FakeGenesys()), "https://fake/oauth/token",
            "demo", "demo", margin: TimeSpan.FromSeconds(5));

        var first = await tokens.GetTokenAsync();
        var second = await tokens.GetTokenAsync();

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Scenario8_jeton_reutilise_tant_qu_il_est_valide()
    {
        var tokens = new TokenProvider(new HttpClient(new FakeGenesys()), "https://fake/oauth/token",
            "demo", "demo", margin: TimeSpan.FromSeconds(1));

        Assert.Equal(await tokens.GetTokenAsync(), await tokens.GetTokenAsync());
    }

    // --- 9. Événement non lié : ignoré ---
    [Theory]
    [InlineData("Logout", "USER_AUTH_SUCCESS")]
    [InlineData("Authenticate", "USER_AUTH_FAILURE")]
    public async Task Scenario9_evenement_non_lie_ignore(string action, string code)
    {
        var result = await Pipeline().ProcessAsync(Login("u1", ["8.8.8.8"], action: action, code: code));

        Assert.StartsWith("[IGNORE]", result);
        Assert.Empty(await Stored());
    }

    [Theory]
    [InlineData("""{"topicName":"channel.metadata","eventBody":{"message":"WebSocket Heartbeat"}}""", "[IGNORE]")]
    [InlineData("""{ "topicName": "v2.audits", "eventBody": { """, "[REJET]")]
    [InlineData("""{"topicName":"v2.audits.entitytype.AuthUser.entityid.u1"}""", "[REJET]")]
    public async Task Scenario9_messages_techniques_ou_casses(string json, string expected)
    {
        Assert.StartsWith(expected, await Pipeline().ProcessAsync(json));
        Assert.Empty(await Stored());
    }

    [Fact]
    public async Task Scenario9_agent_non_surveille_ignore()
    {
        Assert.StartsWith("[IGNORE]", await Pipeline().ProcessAsync(Login("inconnu", ["8.8.8.8"])));
    }

    // --- 10. Redémarrage : l'historique est toujours là ---
    [Fact]
    public async Task Scenario10_historique_garde_apres_redemarrage()
    {
        await Pipeline().ProcessAsync(Login("u1", ["8.8.8.8"]));

        // On ferme toutes les connexions à la base, comme à l'arrêt de l'application.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        await using var db = new AppDb();
        Assert.Equal(1, await db.Logins.CountAsync());
    }

    // --- Bonus : classement des IP ---
    [Theory]
    [InlineData("8.8.8.8", IpKind.Public)]
    [InlineData("10.1.2.3", IpKind.Private)]
    [InlineData("172.20.0.1", IpKind.Private)]
    [InlineData("172.32.0.1", IpKind.Public)]
    [InlineData("192.168.0.1", IpKind.Private)]
    [InlineData("127.0.0.1", IpKind.Private)]
    [InlineData("192.0.2.10", IpKind.Documentation)]
    [InlineData("1.2", IpKind.Invalid)]
    [InlineData("hello", IpKind.Invalid)]
    public void Classement_des_ip(string ip, IpKind expected) =>
        Assert.Equal(expected, IpClassifier.Classify(ip));

    // Plusieurs IP : on garde la publique.
    [Fact]
    public async Task Plusieurs_ip_on_garde_la_publique()
    {
        await Pipeline().ProcessAsync(Login("u1", ["10.0.0.5", "1.1.1.1"]));
        Assert.Equal("1.1.1.1", Assert.Single(await Stored()).IpAddress);
    }
}

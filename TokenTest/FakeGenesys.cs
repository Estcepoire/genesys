using System.Net;
using System.Text;
using System.Text.Json;

// Un faux Genesys pour tester sans vrais identifiants.
public class FakeGenesys : HttpMessageHandler
{
    // Compte les jetons donnés, pour les numéroter.
    private int _count;

    // 7 faux agents.
    private static readonly object[] Users =
    [
        new { id = "u1", name = "Alice Rakoto", email = "alice@example.com" },
        new { id = "u2", name = "Bob Randria", email = "bob@example.com" },
        new { id = "u3", name = "Chloé Martin", email = "chloe@example.com" },
        new { id = "u4", name = "David Rabe", email = "david@example.com" },
        new { id = "u5", name = "Emma Dupont", email = "emma@example.com" },
        new { id = "u6", name = "Fara Andry", email = "fara@example.com" },
        new { id = "u7", name = "Gilles Noël", email = "gilles@example.com" },
    ];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;

        // Demande de jeton : on en donne un nouveau, valable 5 secondes.
        if (path == "/oauth/token")
        {
            _count++;
            return Json(new { access_token = $"jeton-n°{_count}", token_type = "bearer", expires_in = 5 });
        }

        // Liste des utilisateurs : il faut un jeton "Bearer", sinon 401.
        if (path == "/api/v2/users")
        {
            if (request.Headers.Authorization?.Scheme != "Bearer")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

            // On lit pageSize et pageNumber dans l'URL.
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var pageSize = int.Parse(query["pageSize"] ?? "25");
            var pageNumber = int.Parse(query["pageNumber"] ?? "1");

            // On découpe la liste pour ne renvoyer que la page demandée.
            var pageCount = (int)Math.Ceiling(Users.Length / (double)pageSize);
            var entities = Users.Skip((pageNumber - 1) * pageSize).Take(pageSize);

            return Json(new { entities, pageNumber, pageSize, total = Users.Length, pageCount });
        }

        // Recherche : on filtre les faux agents par nom ou email.
        if (path == "/api/v2/users/search")
        {
            var json = request.Content!.ReadAsStringAsync(ct).Result;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var text = root.GetProperty("query")[0].GetProperty("value").GetString()!.ToLower();
            var pageSize = root.GetProperty("pageSize").GetInt32();
            var pageNumber = root.GetProperty("pageNumber").GetInt32();

            var found = Users.Where(u => JsonSerializer.Serialize(u).ToLower().Contains(text)).ToArray();
            var pageCount = (int)Math.Ceiling(found.Length / (double)pageSize);
            var results = found.Skip((pageNumber - 1) * pageSize).Take(pageSize);

            return Json(new { results, pageNumber, pageSize, total = found.Length, pageCount });
        }

        // Création d'un canal : on renvoie l'adresse du faux serveur WebSocket.
        if (path == "/api/v2/notifications/channels")
            return Json(new { id = "canal-demo", connectUri = FakeWebSocketServer.Url });

        // Abonnement : on accepte simplement.
        if (path.EndsWith("/subscriptions"))
            return Json(new { entities = Array.Empty<object>() });

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    // Petite aide pour répondre en JSON.
    private static Task<HttpResponseMessage> Json(object body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        });
}

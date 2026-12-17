using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

// Un utilisateur Genesys, et une page d'utilisateurs.
public record User(string Id, string Name, string? Email);
public record UserPage(List<User> Entities, int PageNumber, int PageSize, int Total, int PageCount);

// La recherche Genesys renvoie "results" au lieu de "entities".
public record SearchPage(List<User>? Results, int PageNumber, int PageSize, int Total, int PageCount);

// Récupère les utilisateurs Genesys, page par page.
public class UsersClient
{
    private readonly HttpClient _http;
    private readonly TokenProvider _tokens;
    private readonly string _apiBase;

    public UsersClient(HttpClient http, TokenProvider tokens, string apiBase)
    {
        _http = http;
        _tokens = tokens;
        _apiBase = apiBase;
    }

    // Une seule page, avec une recherche par nom ou email si "search" est rempli.
    public async Task<UserPage> GetPageAsync(int pageNumber, int pageSize, string? search = null)
    {
        if (!string.IsNullOrWhiteSpace(search))
            return await SearchAsync(pageNumber, pageSize, search.Trim());

        var url = $"{_apiBase}/api/v2/users?pageSize={pageSize}&pageNumber={pageNumber}";

        // Deux essais : si le jeton est refusé (401), on en prend un neuf et on recommence.
        for (var essai = 1; essai <= 2; essai++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);

            // On montre le badge : "Bearer" + le jeton.
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync());

            var response = await _http.SendAsync(request);

            if (response.StatusCode == HttpStatusCode.Unauthorized && essai == 1)
            {
                Console.WriteLine("  ! 401 reçu, on renouvelle le jeton");
                _tokens.Invalidate();
                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw new Exception($"Erreur Genesys : HTTP {(int)response.StatusCode}");

            return (await response.Content.ReadFromJsonAsync<UserPage>())!;
        }

        throw new Exception("Jeton toujours refusé après renouvellement");
    }

    // GET /users ne filtre pas par nom : on passe par POST /users/search.
    private async Task<UserPage> SearchAsync(int pageNumber, int pageSize, string search)
    {
        var body = new
        {
            pageNumber,
            pageSize,
            query = new[] { new { type = "QUERY_STRING", fields = new[] { "name", "email" }, value = search } },
        };

        for (var essai = 1; essai <= 2; essai++)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{_apiBase}/api/v2/users/search");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetTokenAsync());
            request.Content = JsonContent.Create(body);

            var response = await _http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized && essai == 1)
            {
                _tokens.Invalidate();
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new Exception($"Erreur Genesys : HTTP {(int)response.StatusCode}");

            var r = (await response.Content.ReadFromJsonAsync<SearchPage>())!;
            return new UserPage(r.Results ?? [], r.PageNumber, r.PageSize, r.Total, r.PageCount);
        }

        throw new Exception("Jeton toujours refusé après renouvellement");
    }

    // Toutes les pages, l'une après l'autre.
    public async Task<List<User>> GetAllAsync(int pageSize)
    {
        var all = new List<User>();
        var pageNumber = 1;

        while (true)
        {
            var page = await GetPageAsync(pageNumber, pageSize);
            Console.WriteLine($"Page {page.PageNumber}/{page.PageCount} : {page.Entities.Count} utilisateur(s)");
            all.AddRange(page.Entities);

            // Dernière page atteinte ? On s'arrête.
            if (pageNumber >= page.PageCount) break;
            pageNumber++;
        }

        return all;
    }
}

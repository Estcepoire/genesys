using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;

// Garde un jeton valide sous la main et le renouvelle quand il va expirer.
public class TokenProvider
{
    private readonly HttpClient _http;
    private readonly string _tokenUrl;
    private readonly string _basic;
    private readonly TimeSpan _margin;

    // Le jeton actuel et son heure d'expiration.
    private string? _token;
    private DateTime _expiresAt;

    public TokenProvider(HttpClient http, string tokenUrl, string clientId, string secret, TimeSpan margin)
    {
        _http = http;
        _tokenUrl = tokenUrl;

        // "ID:SECRET" en base64, comme l'option -u de curl.
        _basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}"));

        // On renouvelle un peu avant l'expiration, par sécurité.
        _margin = margin;
    }

    public async Task<string> GetTokenAsync()
    {
        // Jeton encore bon ? On le réutilise.
        if (_token != null && DateTime.UtcNow < _expiresAt - _margin)
        {
            Console.WriteLine("  -> jeton réutilisé (cache)");
            return _token;
        }

        // Sinon, on en demande un nouveau à Genesys.
        Console.WriteLine("  -> demande d'un NOUVEAU jeton");
        var request = new HttpRequestMessage(HttpMethod.Post, _tokenUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _basic);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials"
        });

        var response = await _http.SendAsync(request);

        // Refusé : on affiche seulement le code, pas le détail.
        if (!response.IsSuccessStatusCode)
            throw new Exception($"Échec OAuth : HTTP {(int)response.StatusCode}");

        var data = await response.Content.ReadFromJsonAsync<TokenResponse>()
                   ?? throw new Exception("Réponse OAuth vide");

        // On garde le jeton et on note quand il expire.
        _token = data.AccessToken;
        _expiresAt = DateTime.UtcNow.AddSeconds(data.ExpiresIn);
        return _token;
    }

    // Si Genesys répond 401, on oublie le jeton pour en redemander un.
    public void Invalidate() => _token = null;

    // La réponse JSON de Genesys.
    private record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

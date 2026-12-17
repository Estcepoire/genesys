using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

// Une position géographique (tout peut manquer).
public record GeoLocation(string? Country, string? Region, string? City, double? Latitude, double? Longitude);

// Trouve la position approximative d'une IP avec ipapi.co.
// Ne plante jamais : renvoie null si on ne peut pas savoir.
public class GeoLocator
{
    private readonly HttpClient _http;

    // On garde les réponses : même IP = pas de nouvel appel.
    private readonly Dictionary<string, GeoLocation> _cache = new();

    // Si le quota est dépassé, on arrête d'appeler jusqu'à cette heure.
    private DateTime _pausedUntil = DateTime.MinValue;

    public GeoLocator(HttpClient http)
    {
        _http = http;

        // Sans "User-Agent", ipapi.co refuse avec 429.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentLoginMonitor/1.0");
    }

    public async Task<GeoLocation?> LocateAsync(string? ip)
    {
        switch (IpClassifier.Classify(ip))
        {
            case IpKind.Invalid:
            case IpKind.Private:
                return null;                     // impossible à localiser
            case IpKind.Documentation:
                return Simulated(ip!);           // IP fictive : position fictive
        }

        if (_cache.TryGetValue(ip!, out var known)) return known;

        if (DateTime.UtcNow < _pausedUntil)
        {
            Console.WriteLine("     (géolocalisation en pause : quota dépassé)");
            return null;
        }

        try
        {
            // 5 secondes maximum : on ne bloque pas tout si le service est lent.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var response = await _http.GetAsync($"https://ipapi.co/{ip}/json/", timeout.Token);

            // Trop d'appels : on se met en pause 15 minutes.
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _pausedUntil = DateTime.UtcNow.AddMinutes(15);
                Console.WriteLine("     (quota du service dépassé)");
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"     (service indisponible : HTTP {(int)response.StatusCode})");
                return null;
            }

            var data = await response.Content.ReadFromJsonAsync<IpApiResponse>(timeout.Token);
            if (data == null || data.Error)
            {
                Console.WriteLine($"     (service : {data?.Reason ?? "réponse vide"})");
                return null;
            }

            var geo = new GeoLocation(data.Country, data.Region, data.City, data.Latitude, data.Longitude);
            _cache[ip!] = geo;
            return geo;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Pas de réseau, service en panne, trop lent...
            Console.WriteLine($"     (service injoignable : {ex.GetType().Name})");
            return null;
        }
    }

    // Positions inventées mais stables pour les IP de documentation.
    private static GeoLocation Simulated(string ip)
    {
        GeoLocation[] places =
        [
            new("United Kingdom", "England", "London", 51.51, -0.13),
            new("France", "Île-de-France", "Paris", 48.86, 2.35),
            new("Madagascar", "Analamanga", "Antananarivo", -18.88, 47.51),
            new("Mauritius", "Plaines Wilhems", "Quatre Bornes", -20.26, 57.48),
        ];
        var last = int.Parse(ip.Split('.')[^1]);
        return places[last % places.Length];
    }

    // La réponse JSON d'ipapi.co.
    private record IpApiResponse(
        [property: JsonPropertyName("country_name")] string? Country,
        [property: JsonPropertyName("region")] string? Region,
        [property: JsonPropertyName("city")] string? City,
        [property: JsonPropertyName("latitude")] double? Latitude,
        [property: JsonPropertyName("longitude")] double? Longitude,
        [property: JsonPropertyName("error")] bool Error,
        [property: JsonPropertyName("reason")] string? Reason);
}

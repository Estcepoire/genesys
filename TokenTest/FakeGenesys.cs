using System.Net;
using System.Text;

// Un faux Genesys pour tester sans vrais identifiants.
public class FakeGenesys : HttpMessageHandler
{
    // Compte les jetons donnés, pour les numéroter.
    private int _count;

    // Répond à chaque demande avec un nouveau jeton valable 5 secondes.
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        _count++;
        var json = $$"""{"access_token":"jeton-n°{{_count}}","token_type":"bearer","expires_in":5}""";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }
}

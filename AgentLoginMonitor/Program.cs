using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// SignalR pour pousser les mises à jour vers la page.
builder.Services.AddSignalR();

// Le Monitor est créé une seule fois, et démarré en arrière-plan.
builder.Services.AddSingleton<Monitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Monitor>());

// Connexion administrateur par cookie.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.HttpOnly = true;                              // illisible par JavaScript
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always;     // envoyé seulement en HTTPS
        o.Cookie.SameSite = SameSiteMode.Strict;               // pas envoyé depuis un autre site
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.LoginPath = "/login.html";
    });
builder.Services.AddAuthorization();

// Au plus 5 essais de connexion par minute et par adresse IP.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

// Crée la base ou la met à jour (migrations) avant tout.
await using (var db = new AppDb())
    await db.Database.MigrateAsync();

app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Sans connexion : seule la page de connexion est accessible.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    var isPublic = path == "/login.html" || path == "/api/login";

    if (!isPublic && ctx.User.Identity?.IsAuthenticated != true)
    {
        // Les appels d'API reçoivent 401 ; les pages sont redirigées vers la connexion.
        if (path.StartsWith("/api") || path.StartsWith("/hub")) ctx.Response.StatusCode = 401;
        else ctx.Response.Redirect("/login.html");
        return;
    }
    await next();
});

// Les pages web (wwwroot).
app.UseDefaultFiles();
app.UseStaticFiles();

// Connexion : compare avec le compte administrateur de la configuration.
app.MapPost("/api/login", async (LoginRequest req, HttpContext ctx, IConfiguration config) =>
{
    var user = config["Admin:Username"];
    var pass = config["Admin:Password"];
    if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
        return Results.Problem("Compte administrateur non configuré", statusCode: 503);

    // Comparaison à durée constante : le temps de réponse ne révèle rien.
    var ok = SameText(req.Username, user) & SameText(req.Password, pass);
    if (!ok) return Results.Unauthorized();

    var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], CookieAuthenticationDefaults.AuthenticationScheme);
    await ctx.SignInAsync(new ClaimsPrincipal(identity));
    return Results.NoContent();
}).RequireRateLimiting("login");

app.MapPost("/api/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync();
    return Results.NoContent();
});

// Le résumé pour le tableau de bord.
app.MapGet("/api/dashboard", async (Monitor monitor) =>
{
    await using var db = new AppDb();
    var ids = monitor.Agents.Select(a => a.Id).ToList();

    // La dernière connexion de chaque agent surveillé.
    var logins = await db.Logins.Where(l => ids.Contains(l.AgentId)).ToListAsync();
    var last = logins.GroupBy(l => l.AgentId).ToDictionary(g => g.Key, g => g.MaxBy(l => l.LoginDateTime)!);

    var agents = monitor.Agents.Select(a =>
    {
        last.TryGetValue(a.Id, out var l);
        return new
        {
            a.Id, a.Name, a.Email,
            Ip = l?.IpAddress,
            l?.Country,
            l?.City,
            // SQLite perd le fuseau : on rappelle que la date est en UTC.
            LoginTime = l == null ? (DateTime?)null : DateTime.SpecifyKind(l.LoginDateTime, DateTimeKind.Utc),
        };
    }).ToList();

    return new
    {
        Total = agents.Count,
        WithLocation = agents.Count(a => a.Country != null),
        monitor.Status,
        Agents = agents,
    };
});

// Chercher dans les utilisateurs Genesys (page par page).
app.MapGet("/api/users", async (Monitor monitor, int page = 1, string? search = null) =>
{
    if (monitor.Users == null) return Results.Problem("Pas encore prêt, réessayez dans un instant", statusCode: 503);
    try { return Results.Ok(await monitor.Users.GetPageAsync(Math.Max(page, 1), 10, search)); }
    catch (Exception ex) { return Results.Problem(ex.Message, statusCode: 502); }
});

// Les agents surveillés.
app.MapGet("/api/agents", (Monitor monitor) => monitor.Agents);

// Ajouter des agents à surveiller (ceux déjà présents sont ignorés).
app.MapPost("/api/agents", async (List<User> users, Monitor monitor) =>
{
    await using var db = new AppDb();
    var existing = await db.Agents.Select(a => a.Id).ToListAsync();

    foreach (var u in users.Where(u => !existing.Contains(u.Id)).DistinctBy(u => u.Id))
        db.Agents.Add(new MonitoredAgent { Id = u.Id, Name = u.Name, Email = u.Email });

    await db.SaveChangesAsync();
    await monitor.ReloadAgentsAsync();
    return Results.NoContent();
});

// Arrêter de surveiller un agent (son historique est gardé).
app.MapDelete("/api/agents/{id}", async (string id, Monitor monitor) =>
{
    await using var db = new AppDb();
    await db.Agents.Where(a => a.Id == id).ExecuteDeleteAsync();
    await monitor.ReloadAgentsAsync();
    return Results.NoContent();
});

// L'historique des connexions, avec filtres, du plus récent au plus ancien.
app.MapGet("/api/history", async (string? agentId, string? name, string? country, DateTime? from, DateTime? to) =>
{
    await using var db = new AppDb();
    var q = db.Logins.AsQueryable();

    if (!string.IsNullOrWhiteSpace(agentId)) q = q.Where(l => l.AgentId == agentId);
    if (!string.IsNullOrWhiteSpace(name)) q = q.Where(l => l.AgentName != null && EF.Functions.Like(l.AgentName, $"%{name}%"));
    if (!string.IsNullOrWhiteSpace(country)) q = q.Where(l => l.Country != null && EF.Functions.Like(l.Country, $"%{country}%"));

    // Les dates sont en UTC dans la base.
    if (from != null) q = q.Where(l => l.LoginDateTime >= from.Value.ToUniversalTime());
    if (to != null) q = q.Where(l => l.LoginDateTime <= to.Value.ToUniversalTime());

    var rows = await q.OrderByDescending(l => l.LoginDateTime).Take(500).ToListAsync();

    // SQLite perd le fuseau : on rappelle que les dates sont en UTC.
    foreach (var r in rows)
    {
        r.LoginDateTime = DateTime.SpecifyKind(r.LoginDateTime, DateTimeKind.Utc);
        r.CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc);
    }
    return rows;
});

// Simulateur : le corps de la requête est traité comme un message de la WebSocket.
app.MapPost("/api/simulate", async (HttpRequest req, Monitor monitor) =>
{
    using var reader = new StreamReader(req.Body);
    var json = await reader.ReadToEndAsync();
    return new { Result = await monitor.SimulateAsync(json) };
});

app.MapHub<DashboardHub>("/hub");

app.Run();

static bool SameText(string? a, string b) =>
    CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(a ?? "")),
        SHA256.HashData(Encoding.UTF8.GetBytes(b)));

record LoginRequest(string? Username, string? Password);

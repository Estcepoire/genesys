using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// SignalR pour pousser les mises à jour vers la page.
builder.Services.AddSignalR();

// Le Monitor est créé une seule fois, et démarré en arrière-plan.
builder.Services.AddSingleton<Monitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Monitor>());

var app = builder.Build();

// Crée la base ou la met à jour (migrations) avant tout.
await using (var db = new AppDb())
    await db.Database.MigrateAsync();

// La page web (wwwroot/index.html).
app.UseDefaultFiles();
app.UseStaticFiles();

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

app.MapHub<DashboardHub>("/hub");

app.Run();

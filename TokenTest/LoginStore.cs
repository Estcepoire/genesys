using Microsoft.EntityFrameworkCore;

// Enregistre les connexions, sans jamais créer de doublon.
public static class LoginStore
{
    // Renvoie true si enregistré, false si c'était un doublon.
    public static async Task<bool> SaveAsync(LoginEvent e, GeoLocation? geo)
    {
        await using var db = new AppDb();

        // 1re protection : on regarde si l'événement est déjà là.
        if (await db.Logins.AnyAsync(l => l.EventId == e.EventId))
            return false;

        // Le vrai nom et l'email viennent de la liste des agents surveillés ;
        // l'événement, lui, ne donne souvent que l'email dans entity.name.
        var agent = await db.Agents.FindAsync(e.AgentId);

        db.Logins.Add(new LoginRecord
        {
            EventId = e.EventId,
            AgentId = e.AgentId,
            AgentName = agent?.Name ?? e.AgentName,
            Email = agent?.Email ?? (e.AgentName != null && e.AgentName.Contains('@') ? e.AgentName : null),
            IpAddress = e.Ip,
            Country = geo?.Country,
            Region = geo?.Region,
            City = geo?.City,
            Latitude = geo?.Latitude,
            Longitude = geo?.Longitude,
            LoginDateTime = e.LoginTime,
            CreatedAt = DateTime.UtcNow,
        });

        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            // 2e protection : si deux copies arrivent en même temps,
            // l'index unique refuse la seconde.
            return false;
        }
    }

    // Les dernières connexions, de la plus récente à la plus ancienne.
    public static async Task<List<LoginRecord>> LatestAsync(int count)
    {
        await using var db = new AppDb();
        return await db.Logins.OrderByDescending(l => l.LoginDateTime).Take(count).ToListAsync();
    }

    // L'agent fait-il partie des agents surveillés ?
    public static async Task<bool> IsMonitoredAsync(string agentId)
    {
        await using var db = new AppDb();
        return await db.Agents.AnyAsync(a => a.Id == agentId);
    }

    public static async Task<int> CountAsync()
    {
        await using var db = new AppDb();
        return await db.Logins.CountAsync();
    }
}

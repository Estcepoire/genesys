using Microsoft.EntityFrameworkCore;

// Une ligne de l'historique : les champs demandés par le PDF (section 4.6).
public class LoginRecord
{
    public int Id { get; set; }
    public required string EventId { get; set; }
    public required string AgentId { get; set; }
    public string? AgentName { get; set; }
    public string? Email { get; set; }
    public string? IpAddress { get; set; }
    public string? Country { get; set; }
    public string? Region { get; set; }
    public string? City { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime LoginDateTime { get; set; }
    public DateTime CreatedAt { get; set; }
}

// Un agent choisi par l'administrateur pour être surveillé.
public class MonitoredAgent
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string? Email { get; set; }
}

// La base de données (un simple fichier SQLite).
public class AppDb : DbContext
{
    public DbSet<LoginRecord> Logins => Set<LoginRecord>();
    public DbSet<MonitoredAgent> Agents => Set<MonitoredAgent>();

    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.UseSqlite("Data Source=logins.db");

    protected override void OnModelCreating(ModelBuilder model)
    {
        // EventId unique : la base elle-même refuse les doublons.
        model.Entity<LoginRecord>().HasIndex(l => l.EventId).IsUnique();

        // Pour retrouver vite l'historique d'un agent, trié par date.
        model.Entity<LoginRecord>().HasIndex(l => new { l.AgentId, l.LoginDateTime });
    }
}

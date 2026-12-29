using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Vroomserv.Server.Data;

public enum Role { Admin, Driver }
public enum EventState { Draft, Preparing, Ready }

public class User
{
    public int Id { get; set; }
    public required string Username { get; set; }
    public required string PasswordHash { get; set; }
    public Role Role { get; set; }
    public bool MustChangePassword { get; set; }
    /// <summary>Changes whenever existing sign-ins must stop working.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime? LastSeen { get; set; }
}

public class EventRow
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public int? OwnerId { get; set; }
    public User? Owner { get; set; }
    public EventState State { get; set; }
    /// <summary>To be made ready as soon as the first upload of its race files has arrived.</summary>
    public bool WaitingForFiles { get; set; }
    /// <summary>Why the last get-ready failed.</summary>
    public string? Problem { get; set; }
    public string? Note { get; set; }
    public bool Imported { get; set; }
    /// <summary>The <c>EventInput</c> as JSON.</summary>
    public required string InputJson { get; set; }
    /// <summary>ini text of an imported event, so settings the app does not know survive editing.</summary>
    public string? BaseServerIni { get; set; }
    /// <summary>Imported entry list, kept while the cars are unchanged.</summary>
    public string? BaseEntryIni { get; set; }
    public int Slots { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A folder that was imported once, so a deleted event does not come back.</summary>
public class ImportedFolder
{
    public int Id { get; set; }
    public required string Name { get; set; }
}

public class ActivityEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public required string Text { get; set; }
}

/// <summary>A user's paired Vroom Helper, one at most. Only a hash of its token is kept.</summary>
public class HelperPairing
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public required string TokenHash { get; set; }
}

public class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<EventRow> Events => Set<EventRow>();
    public DbSet<ImportedFolder> ImportedFolders => Set<ImportedFolder>();
    public DbSet<ActivityEntry> Activity => Set<ActivityEntry>();
    public DbSet<HelperPairing> HelperPairings => Set<HelperPairing>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>().Property(u => u.Username).UseCollation("NOCASE");
        model.Entity<User>().HasIndex(u => u.Username).IsUnique();
        // Events of a removed user stay.
        model.Entity<EventRow>().HasOne(e => e.Owner).WithMany().HasForeignKey(e => e.OwnerId)
            .OnDelete(DeleteBehavior.SetNull);
        model.Entity<HelperPairing>().HasOne<User>().WithMany().HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<HelperPairing>().HasIndex(p => p.UserId).IsUnique();
        model.Entity<ImportedFolder>().HasIndex(f => f.Name).IsUnique();
    }
}

/// <summary>Used only by <c>dotnet ef</c> to write migrations.</summary>
public class DesignTimeDb : IDesignTimeDbContextFactory<AppDb>
{
    public AppDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDb>().UseSqlite("Data Source=design.db").Options);
}

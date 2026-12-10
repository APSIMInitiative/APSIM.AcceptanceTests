using Microsoft.EntityFrameworkCore;
namespace AcceptanceTestsWebAPI.Data;

/// <summary>Persists pull request attempts and the tasks used to track completion.</summary>
public class AcceptanceTestsDbContext(DbContextOptions<AcceptanceTestsDbContext> options) : DbContext(options)
{
    public DbSet<AcceptanceJobEntity> PullRequests => Set<AcceptanceJobEntity>();
    public DbSet<AcceptanceTaskEntity> Tasks => Set<AcceptanceTaskEntity>();
    public DbSet<SingleUseTokenEntity> SingleUseTokens => Set<SingleUseTokenEntity>();
    public IQueryable<AcceptanceJobEntity> CurrentPullRequests => PullRequests.Where(run =>
        run.Id == PullRequests.Where(other =>
                other.PullRequestNumber == run.PullRequestNumber && other.Commit == run.Commit)
            .OrderByDescending(other => other.StartTime)
            .ThenByDescending(other => other.Id)
            .Select(other => other.Id)
            .First());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AcceptanceJobEntity>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired();
            entity.HasIndex(e => new { e.PullRequestNumber, e.Commit, e.StartTime });
            entity.HasIndex(e => e.Name).IsUnique().HasFilter("\"Name\" <> ''");
        });
        modelBuilder.Entity<AcceptanceTaskEntity>(entity =>
        {
            entity.ToTable("Jobs");
            // The job ID and task path together identify one task.
            entity.HasKey(e => new { e.RunId, e.Path });
            entity.HasOne(e => e.Run).WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SingleUseTokenEntity>(entity =>
        {
            entity.ToTable("SingleUseTokens");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Jti).HasMaxLength(64).IsRequired();
            entity.Property(row => row.Purpose).HasMaxLength(32).IsRequired();
            entity.HasIndex(row => row.Jti).IsUnique();
            entity.Property(row => row.CreatedAtUtc).IsRequired();
            entity.Property(row => row.ExpiresAtUtc).IsRequired();
        });
    }
}

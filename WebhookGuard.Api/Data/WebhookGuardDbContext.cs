using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using WebhookGuard.Api.Models;

namespace WebhookGuard.Api.Data;

public class WebhookGuardDbContext(DbContextOptions<WebhookGuardDbContext> options) : DbContext(options)
{
    public DbSet<IntegrationSchema> IntegrationSchemas => Set<IntegrationSchema>();
    public DbSet<WebhookEvent> WebhookEvents => Set<WebhookEvent>();
    public DbSet<RepairProposal> RepairProposals => Set<RepairProposal>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<IntegrationSchema>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.SourceName).IsUnique();
            entity.Property(e => e.SourceName).HasMaxLength(128).IsRequired();
        });

        modelBuilder.Entity<WebhookEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.Property(e => e.IdempotencyKey).HasMaxLength(256).IsRequired();
            entity.Property(e => e.SourceName).HasMaxLength(128).IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
        });

        modelBuilder.Entity<RepairProposal>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.WebhookEvent)
                .WithMany(w => w.RepairProposals)
                .HasForeignKey(e => e.WebhookEventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            var dateTimeOffsetConverter = new DateTimeOffsetToBinaryConverter();
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(dateTimeOffsetConverter);
                    }
                }
            }
        }
    }
}

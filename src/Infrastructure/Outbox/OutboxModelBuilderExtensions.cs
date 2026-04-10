using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Outbox;

public static class OutboxModelBuilderExtensions
{
    /// <summary>
    /// Registers the <see cref="OutboxMessage"/> entity scoped to the given
    /// module schema. Call this inside every module's OnModelCreating instead
    /// of manually repeating the table/column mapping.
    /// </summary>
    public static ModelBuilder ApplyOutboxConfiguration(
        this ModelBuilder modelBuilder,
        string schema)
    {
        modelBuilder.Entity<OutboxMessage>(builder =>
        {
            builder.ToTable("outbox_messages", schema);

            builder.HasKey(o => o.Id);

            builder.Property(o => o.Content).HasColumnType("jsonb");
        });

        return modelBuilder;
    }
}

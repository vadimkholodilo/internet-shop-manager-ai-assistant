using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ShopConnector.Application.Events;

namespace ShopConnector.Persistence;

/// <summary>
/// The connector's own database: only the outbox of reported changes, never catalog data. Names are set here explicitly
/// (snake_case) so the schema in data-model.md is what the migrations create. Built for EF Core's Native AOT mode: the
/// compiled model and the precompiled queries are generated at publish (research R3).
/// </summary>
internal sealed class ConnectorDbContext(DbContextOptions<ConnectorDbContext> options) : DbContext(options)
{
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<OutboxEvent>();
        outbox.ToTable("outbox_events");
        outbox.HasKey(e => e.EventId).HasName("pk_outbox_events");

        outbox.Property(e => e.EventId).HasColumnName("event_id").HasMaxLength(100);
        outbox.Property(e => e.Sequence).HasColumnName("sequence").UseIdentityAlwaysColumn();
        outbox.Property(e => e.EntityType).HasColumnName("entity_type").HasMaxLength(16).HasConversion(new EntityTypeConverter());
        outbox.Property(e => e.EntityId).HasColumnName("entity_id").HasMaxLength(255);
        outbox.Property(e => e.Change).HasColumnName("change").HasMaxLength(16).HasConversion(new ChangeKindConverter());
        outbox.Property(e => e.OccurredAt).HasColumnName("occurred_at");
        outbox.Property(e => e.ReceivedAt).HasColumnName("received_at");
        outbox.Property(e => e.PublishedAt).HasColumnName("published_at");

        outbox.HasIndex(e => e.Sequence).IsUnique().HasDatabaseName("ux_outbox_events_sequence");
        // The publisher's query: pending rows in order.
        outbox.HasIndex(e => e.Sequence).HasDatabaseName("ix_outbox_events_pending").HasFilter("published_at IS NULL");
        // The clean-up's query: published rows by age.
        outbox.HasIndex(e => e.PublishedAt).HasDatabaseName("ix_outbox_events_published_at").HasFilter("published_at IS NOT NULL");
    }

    // Lower-case words in the table, the same as on the wire; explicit switches instead of Enum.Parse keep them fixed.

    private sealed class EntityTypeConverter() : ValueConverter<CatalogEntityType, string>(
        value => value == CatalogEntityType.Product ? "product" : "category",
        text => text == "product" ? CatalogEntityType.Product : CatalogEntityType.Category);

    private sealed class ChangeKindConverter() : ValueConverter<CatalogChangeKind, string>(
        value => value == CatalogChangeKind.Changed ? "changed" : "deleted",
        text => text == "changed" ? CatalogChangeKind.Changed : CatalogChangeKind.Deleted);
}

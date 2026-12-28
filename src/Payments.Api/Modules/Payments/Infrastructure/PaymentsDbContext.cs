using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Domain;
using Payments.Api.Modules.Webhooks.Domain;
using Payments.Api.Shared.Outbox;

namespace Payments.Api.Modules.Payments.Infrastructure;

/// <summary>
/// Un solo DbContext (monolito modular, una base). Cada módulo mapea sus tablas;
/// los módulos no se leen las tablas entre sí: se comunican por eventos.
/// </summary>
public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentStatusHistory> PaymentStatusHistory => Set<PaymentStatusHistory>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Payment>(e =>
        {
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Amount).HasPrecision(18, 2);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            // RowVersion lo genera SQL Server; en otros proveedores (tests SQLite) es token manual.
            if (Database.ProviderName?.Contains("SqlServer") == true)
                e.Property(p => p.RowVersion).IsRowVersion();
            else
                e.Property(p => p.RowVersion).IsConcurrencyToken()
                    .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<byte[]>(
                        (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, x) => h * 31 + x), v => v.ToArray()));
            e.HasIndex(p => new { p.MerchantId, p.IdempotencyKey }).IsUnique();
            e.HasMany(p => p.History).WithOne().HasForeignKey(h => h.PaymentId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<PaymentStatusHistory>(e =>
        {
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).ValueGeneratedNever();
            e.Property(h => h.FromStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(h => h.ToStatus).HasConversion<string>().HasMaxLength(20);
        });
        b.Entity<WebhookDelivery>(e =>
        {
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).ValueGeneratedNever();
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(d => new { d.Status, d.NextRetryAt });
        });
        b.Entity<OutboxMessage>(e =>
        {
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).ValueGeneratedNever();
            e.HasIndex(m => m.PublishedAt);
        });
        b.Entity<InboxMessage>(e => e.HasKey(m => new { m.MessageId, m.Consumer }));
    }
}

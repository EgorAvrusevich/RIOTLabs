using Microsoft.EntityFrameworkCore;
using OnlineStore.Shared.Models;

namespace OnlineStore.Server.Data;

/// <summary>
/// Резервный экземпляр хранения данных (Replica).
/// Схема совпадает с AppDbContext, но файл базы другой (replica.db).
/// </summary>
public class ReplicaDbContext : DbContext
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Payment> Payments => Set<Payment>();

    public static string DbPath { get; } = Environment.GetEnvironmentVariable("ONLINESTORE_REPLICA_DB_PATH")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OnlineStore", "replica.db");

    public ReplicaDbContext()
    {
    }

    public ReplicaDbContext(DbContextOptions<ReplicaDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var directory = Path.GetDirectoryName(DbPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            optionsBuilder.UseSqlite($"Data Source={DbPath};Pooling=false");
        }
    }

    // Конфигурация модели полностью совпадает с AppDbContext.
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Name).IsRequired().HasMaxLength(200);
            entity.Property(c => c.Email).IsRequired().HasMaxLength(200);
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).IsRequired().HasMaxLength(200);
            entity.Property(p => p.Price).HasConversion<double>();
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Status).HasConversion<string>();
            entity.Property(o => o.CreatedAt).IsRequired();
            entity.OwnsMany(o => o.Items, items =>
            {
                items.ToTable("OrderItems");
                items.Property<int>("Id");
                items.HasKey("Id");
                items.Property(i => i.UnitPrice).HasConversion<double>();
                items.WithOwner().HasForeignKey("OrderId");
            });
            entity.Ignore(o => o.TotalAmount);
        });

        modelBuilder.Entity<Payment>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Amount).HasConversion<double>();
            entity.HasOne<Order>()
                  .WithMany()
                  .HasForeignKey(p => p.OrderId)
                  .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public static void EnsureCreatedAndSeeded()
    {
        using var db = new ReplicaDbContext();
        db.Database.EnsureCreated();
        using var primary = new AppDbContext();
        DbInitializer.SeedReplica(db, primary);
    }
}
